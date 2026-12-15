using System.Net;
using System.Net.Http;
using System.Text;
using FlmConsole.Core.Http;

namespace FlmConsole.Tests;

/// <summary>
/// The server client is reconfigured when the user picks a different port.
/// HttpClient's BaseAddress/Timeout cannot be changed after the first request,
/// so the client must use absolute request URIs instead.
/// </summary>
public class FlmServerClientTests
{
    private const string JsonBody = """{"version":"1.0.14"}""";

    [Fact]
    public async Task Reconfigure_SwitchesPortAfterARequest()
    {
        var handler = new RecordingHandler(JsonBody);
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);

        Assert.Equal("1.0.14", await client.GetVersionAsync());

        client.Reconfigure(new FlmServerOptions { Host = "127.0.0.1", Port = 52626 });
        Assert.Equal("1.0.14", await client.GetVersionAsync());

        Assert.Equal(2, handler.Uris.Count);
        Assert.Equal(52625, handler.Uris[0].Port);
        Assert.Equal(52626, handler.Uris[1].Port);
    }

    [Theory]
    [InlineData("*", "127.0.0.1")]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("::", "::1")]
    [InlineData("[::]", "::1")]
    [InlineData("::1", "::1")]
    [InlineData("[::1]", "::1")]
    public async Task Reconfigure_WildcardAndIpv6Hosts_UseAConnectableUri(string bindHost, string expectedHost)
    {
        var handler = new RecordingHandler(JsonBody);
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);
        client.Reconfigure(new FlmServerOptions { Host = bindHost, Port = 52625 });

        Assert.Equal("1.0.14", await client.GetVersionAsync());

        var uri = Assert.Single(handler.Uris);
        var literal = expectedHost.Contains(':') ? $"[{expectedHost}]" : expectedHost;
        Assert.Equal($"http://{literal}:52625/v1/version", uri.AbsoluteUri);
    }

    [Theory]
    [InlineData("*", "http://127.0.0.1:52625/")]
    [InlineData("0.0.0.0", "http://127.0.0.1:52625/")]
    [InlineData("127.0.0.1", "http://127.0.0.1:52625/")]
    [InlineData("::", "http://[::1]:52625/")]
    [InlineData("[::]", "http://[::1]:52625/")]
    [InlineData("::1", "http://[::1]:52625/")]
    [InlineData("[::1]", "http://[::1]:52625/")]
    [InlineData("localhost", "http://localhost:52625/")]
    [InlineData(" 127.0.0.1 ", "http://127.0.0.1:52625/")]
    public void BaseUri_NormalizesHost(string host, string expected)
    {
        var options = new FlmServerOptions { Host = host, Port = 52625 };

        Assert.Equal(expected, options.BaseUri.AbsoluteUri);
        Assert.Equal(expected + "v1", options.ApiBaseUrl);
    }

    [Fact]
    public async Task Transcription_UsesTheUnboundedClient()
    {
        var path = await CreateTempAudioAsync();

        var regular = new CountingHandler("""{"text":"regular"}""");
        var unlimited = new CountingHandler("""{"text":"unlimited"}""", delay: TimeSpan.FromMilliseconds(250));
        // The regular client would abort this delay; the transcription client
        // must not, or a long Whisper job would look like a user cancel.
        using var regularHttp = new HttpClient(regular) { Timeout = TimeSpan.FromMilliseconds(50) };
        using var unlimitedHttp = new HttpClient(unlimited) { Timeout = Timeout.InfiniteTimeSpan };

        try
        {
            var client = new FlmServerClient(regularHttp, unlimitedHttp);
            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "whisper:1.5b",
            }))
            {
                chunks.Add(chunk);
            }

            Assert.Equal(0, regular.Calls);
            Assert.Equal(1, unlimited.Calls);
            var final = Assert.Single(chunks);
            Assert.Equal(TranscriptionChunkKind.Final, final.Kind);
            Assert.Equal("unlimited", final.Text);
            Assert.Equal("""{"text":"unlimited"}""", final.RawText);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ------------------------------------------------------------ transcription

    [Fact]
    public async Task Transcribe_BuildsCurlCompatibleUtf8MultipartBody_AndStreamsIt()
    {
        var audio = new byte[] { 0x01, 0x02, 0x03, 0xFE, 0xFF };
        var dir = Path.Combine(Path.GetTempPath(), $"flm-multipart-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, "会议录音.mp3");
        await File.WriteAllBytesAsync(filePath, audio);

        try
        {
            const string sse = "data: {\"type\":\"transcript.text.done\",\"text\":\"ok\"}\n\ndata: [DONE]\n\n";
            var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
            });
            using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            var client = new FlmServerClient(http);

            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = filePath,
                Model = "whisper-v3:turbo",
                ResponseFormat = "json",
                Language = "Chinese",
                Prompt = "热词：人工智能",
                Stream = true,
                ChunkSizeMs = 500,
            }))
            {
                chunks.Add(chunk);
            }

            var contentType = handler.ContentType!;
            Assert.StartsWith("multipart/form-data", contentType, StringComparison.Ordinal);
            // 长度可算出（prefix + 文件 + suffix），但仍流式写出文件，不再把
            // 整段音频放进 MemoryStream/ToArray。
            Assert.True(handler.ContentLength is null || handler.ContentLength > 0);

            var boundary = ExtractBoundary(contentType);
            var prefixBytes = Encoding.UTF8.GetBytes(
                $"--{boundary}\r\n" +
                "Content-Disposition: form-data; name=\"file\"; filename=\"会议录音.mp3\"\r\n" +
                "Content-Type: application/octet-stream\r\n\r\n");
            var body = handler.Body!;
            Assert.True(
                body.Length >= prefixBytes.Length &&
                body.AsSpan(0, prefixBytes.Length).SequenceEqual(prefixBytes),
                Encoding.UTF8.GetString(body[..Math.Min(body.Length, prefixBytes.Length + 40)]));

            var fileStart = prefixBytes.Length;
            Assert.Equal(audio, body.AsSpan(fileStart, audio.Length).ToArray());

            var expectedSuffix =
                "\r\n" +
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"model\"\r\n\r\nwhisper-v3:turbo\r\n" +
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"response_format\"\r\n\r\njson\r\n" +
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"language\"\r\n\r\nChinese\r\n" +
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"prompt\"\r\n\r\n热词：人工智能\r\n" +
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"stream\"\r\n\r\ntrue\r\n" +
                $"--{boundary}\r\nContent-Disposition: form-data; name=\"chunk_size_ms\"\r\n\r\n500\r\n" +
                $"--{boundary}--\r\n";
            Assert.Equal(
                expectedSuffix,
                Encoding.UTF8.GetString(body, fileStart + audio.Length, body.Length - fileStart - audio.Length));
            Assert.Equal(
                prefixBytes.Length + audio.Length + Encoding.UTF8.GetByteCount(expectedSuffix),
                body.Length);

            Assert.Equal("ok", chunks.Single(c => c.Kind == TranscriptionChunkKind.Final).Text);
            Assert.Contains(chunks, c => c.Kind == TranscriptionChunkKind.Completed);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("json", """{"text":"你好"}""", "你好", true)]
    [InlineData("verbose_json", """{"text":"你好","segments":[]}""", "你好", true)]
    [InlineData("text", "你好世界", "你好世界", false)]
    [InlineData("srt", "1\n00:00:00,000 --> 00:00:01,000\n你好\n", null, false)]
    [InlineData("vtt", "WEBVTT\n\n00:00.000 --> 00:01.000\n你好\n", null, false)]
    public async Task Transcribe_NonStream_ReturnsFinalWithFormatAppropriateRawText(
        string format,
        string responseBody,
        string? expectedText,
        bool expectRaw)
    {
        var path = await CreateTempAudioAsync();
        try
        {
            var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    responseBody,
                    Encoding.UTF8,
                    format is "json" or "verbose_json" ? "application/json" : "text/plain"),
            });
            using var http = new HttpClient(handler);
            var client = new FlmServerClient(http);

            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "whisper-v3:turbo",
                ResponseFormat = format,
                Stream = false,
            }))
            {
                chunks.Add(chunk);
            }

            var final = Assert.Single(chunks);
            Assert.Equal(TranscriptionChunkKind.Final, final.Kind);
            Assert.Equal(expectedText ?? responseBody, final.Text);
            if (expectRaw)
            {
                Assert.Equal(responseBody, final.RawText);
            }
            else
            {
                Assert.Null(final.RawText);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Transcribe_StreamWithJsonFallback_ReturnsWholeTranscript()
    {
        var path = await CreateTempAudioAsync();
        try
        {
            const string responseBody = """{"text":"整文件转写"}""";
            var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
            });
            using var http = new HttpClient(handler);
            var client = new FlmServerClient(http);

            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "whisper-v3:turbo",
                ResponseFormat = "json",
                Stream = true,
            }))
            {
                chunks.Add(chunk);
            }

            var final = Assert.Single(chunks);
            Assert.Equal(TranscriptionChunkKind.Final, final.Kind);
            Assert.Equal("整文件转写", final.Text);
            Assert.Equal(responseBody, final.RawText);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Transcribe_StreamSse_ParsesDeltasDoneAndCompletion()
    {
        var path = await CreateTempAudioAsync();
        try
        {
            const string sse =
                "data: {\"type\":\"transcript.text.delta\",\"delta\":\"你好\"}\n\n" +
                "data: {\"type\":\"transcript.text.delta\",\"delta\":\"世界\"}\n\n" +
                "data: {\"type\":\"transcript.text.done\",\"text\":\"你好世界\"}\n\n" +
                "data: [DONE]\n\n";
            var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
            });
            using var http = new HttpClient(handler);
            var client = new FlmServerClient(http);

            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "r2t2:1.7b",
                Stream = true,
            }))
            {
                chunks.Add(chunk);
            }

            Assert.Equal(
                new[]
                {
                    TranscriptionChunkKind.Delta,
                    TranscriptionChunkKind.Delta,
                    TranscriptionChunkKind.Final,
                    TranscriptionChunkKind.Completed,
                },
                chunks.Select(c => c.Kind).ToArray());
            Assert.Equal("你好", chunks[0].Text);
            Assert.Equal("世界", chunks[1].Text);
            Assert.Equal("你好世界", chunks[2].Text);
            Assert.Null(chunks[2].RawText);
            Assert.DoesNotContain(chunks, c => c.Kind == TranscriptionChunkKind.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Transcribe_StreamSseWithoutContent_EmitsError()
    {
        var path = await CreateTempAudioAsync();
        try
        {
            var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: [DONE]\n\n", Encoding.UTF8, "text/event-stream"),
            });
            using var http = new HttpClient(handler);
            var client = new FlmServerClient(http);

            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "r2t2:1.7b",
                Stream = true,
            }))
            {
                chunks.Add(chunk);
            }

            Assert.Contains(chunks, c => c.Kind == TranscriptionChunkKind.Completed);
            var error = Assert.Single(chunks, c => c.Kind == TranscriptionChunkKind.Error);
            Assert.False(string.IsNullOrWhiteSpace(error.Text));
            Assert.DoesNotContain(chunks, c => c.Kind == TranscriptionChunkKind.Final);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Transcribe_StreamWithoutEventStreamContentType_StillDetectsSseBody()
    {
        var path = await CreateTempAudioAsync();
        try
        {
            const string sse =
                "data: {\"type\":\"transcript.text.done\",\"text\":\"流式文本\"}\n\n" +
                "data: [DONE]\n\n";
            var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sse, Encoding.UTF8, "text/plain"),
            });
            using var http = new HttpClient(handler);
            var client = new FlmServerClient(http);

            var chunks = new List<TranscriptionChunk>();
            await foreach (var chunk in client.TranscribeAsync(new TranscriptionRequest
            {
                FilePath = path,
                Model = "r2t2:1.7b",
                Stream = true,
            }))
            {
                chunks.Add(chunk);
            }

            Assert.Equal("流式文本", chunks.Single(c => c.Kind == TranscriptionChunkKind.Final).Text);
            Assert.Contains(chunks, c => c.Kind == TranscriptionChunkKind.Completed);
            Assert.DoesNotContain(chunks, c => c.Kind == TranscriptionChunkKind.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ------------------------------------------------------------ error handling

    [Theory]
    [InlineData("text/html", "<html>not flm</html>")]
    [InlineData("application/json", "not json at all")]
    public async Task Health_200NonJson_IsReportedAsNotReady(string mediaType, string body)
    {
        var handler = new RecordingHandler(body, mediaType);
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);

        var health = await client.GetHealthAsync();

        Assert.NotNull(health);
        Assert.False(health!.IsReady);
        Assert.Null(health.Version);
        Assert.Equal(200, health.StatusCode);
    }

    [Fact]
    public async Task ReadMethods_200NonJson_ReturnSafeDefaultsInsteadOfThrowing()
    {
        var handler = new RecordingHandler("<html>not flm</html>", "text/html");
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);

        Assert.Null(await client.GetVersionAsync());
        Assert.Empty(await client.GetModelsAsync());
        Assert.Empty(await client.GetRunningModelsAsync());
        Assert.Null(await client.GetDevicesAsync());

        var chat = await client.CompleteChatAsync(new ChatRequest
        {
            Model = "qwen3:0.6b",
            Messages = [new ChatMessage { Role = "user", Content = "hi" }],
            Stream = false,
        });
        Assert.False(chat.Success);
    }

    [Fact]
    public async Task CallerCancellation_PropagatesOceFromReadMethods()
    {
        var handler = new RecordingHandler(JsonBody);
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetHealthAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetVersionAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetModelsAsync(cancellationToken: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetDevicesAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetRunningModelsAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteChatAsync(new ChatRequest
        {
            Model = "qwen3:0.6b",
            Messages = [new ChatMessage { Role = "user", Content = "hi" }],
            Stream = false,
        }, cts.Token));
    }

    [Fact]
    public async Task CompleteChatAsync_ErrorBodyReadCancelled_PropagatesOceInsteadOfHttpError()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new CancellingContent(cts),
        });
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteChatAsync(new ChatRequest
        {
            Model = "qwen3:0.6b",
            Messages = [new ChatMessage { Role = "user", Content = "hi" }],
            Stream = false,
        }, cts.Token));
    }

    // ------------------------------------------------------------ helpers

    private static async Task<string> CreateTempAudioAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flm-client-{Guid.NewGuid():N}.wav");
        await File.WriteAllBytesAsync(path, [0x52, 0x49, 0x46, 0x46]);
        return path;
    }

    private static string ExtractBoundary(string contentType)
    {
        var marker = "boundary=";
        var index = contentType.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        Assert.True(index >= 0, contentType);
        var value = contentType[(index + marker.Length)..].Trim();
        var end = value.IndexOf(';');
        if (end >= 0)
        {
            value = value[..end].Trim();
        }

        return value.Trim('"');
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public byte[]? Body { get; private set; }

        public string? ContentType { get; private set; }

        public long? ContentLength { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            ContentType = request.Content?.Headers.ContentType?.ToString();
            ContentLength = request.Content?.Headers.ContentLength;
            Body = request.Content is null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return respond(request);
        }
    }

    private sealed class CancellingContent(CancellationTokenSource cts) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            cts.Cancel();
            return Task.FromException(new OperationCanceledException(cts.Token));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class CountingHandler(string responseBody, TimeSpan? delay = null, string mediaType = "application/json")
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (delay is { } wait)
            {
                await Task.Delay(wait, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, mediaType),
            };
        }
    }

    private sealed class RecordingHandler(string responseBody, string mediaType = "application/json") : HttpMessageHandler
    {
        public List<Uri> Uris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, mediaType),
            });
        }
    }
}
