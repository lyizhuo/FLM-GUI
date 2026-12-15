using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlmConsole.Core.Http;

/// <summary>
/// Settings for reaching a running FLM server.
/// </summary>
public sealed record FlmServerOptions
{
    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 52625;

    /// <summary>Request timeout for non-streaming calls.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Host the client should actually connect to. A server can bind a wildcard
    /// address (<c>0.0.0.0</c>, <c>*</c>, <c>::</c>, <c>[::]</c>); those are not
    /// connectable targets (Windows HttpClient rejects unspecified addresses and
    /// <c>*</c> is not a valid URI host), so they are mapped to loopback.
    /// Brackets around an IPv6 literal are stripped here and re-added in
    /// <see cref="BaseUri"/>.
    /// </summary>
    public string ConnectHost => NormalizeHost(Host);

    public Uri BaseUri
    {
        get
        {
            var host = ConnectHost;
            var literal = host.Contains(':') ? $"[{host}]" : host;
            return new Uri($"http://{literal}:{Port}");
        }
    }

    public string ApiBaseUrl => $"{BaseUri}v1";

    /// <summary>
    /// Maps a bind host to an address the client can connect to. The CLI keeps
    /// the original value; only client-side requests use the normalized one.
    /// </summary>
    public static string NormalizeHost(string? host)
    {
        var value = host?.Trim() ?? string.Empty;
        if (value.Length == 0 || value is "*" or "+")
        {
            return "127.0.0.1";
        }

        if (value.Length > 2 && value[0] == '[' && value[^1] == ']')
        {
            value = value[1..^1];
        }

        if (IPAddress.TryParse(value, out var address))
        {
            if (address.Equals(IPAddress.Any))
            {
                return "127.0.0.1";
            }

            if (address.Equals(IPAddress.IPv6Any))
            {
                return "::1";
            }
        }

        return value;
    }
}

/// <summary>
/// One server-sent event from a streaming response.
/// </summary>
public sealed record SseEvent(string Event, string Data);

/// <summary>
/// The FLM HTTP API: chat completions (streaming and not), transcription,
/// model inventory, device load and health.
/// </summary>
public interface IFlmServerClient
{
    FlmServerOptions Options { get; }

    /// <summary>Points the client at a different host/port (after a restart).</summary>
    void Reconfigure(FlmServerOptions options);

    Task<HealthStatus?> GetHealthAsync(CancellationToken cancellationToken = default);

    Task<string?> GetVersionAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ServerModelInfo>> GetModelsAsync(bool installedOnly = false, CancellationToken cancellationToken = default);

    Task<DeviceSnapshot?> GetDevicesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LoadedModel>> GetRunningModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams a chat completion. Yields text deltas as they arrive and finishes
    /// with the accumulated usage when the server sends it.
    /// </summary>
    IAsyncEnumerable<ChatStreamChunk> StreamChatAsync(
        ChatRequest request,
        CancellationToken cancellationToken = default);

    Task<ChatCompletionResult> CompleteChatAsync(ChatRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Transcribes an audio file. When <see cref="TranscriptionRequest.Stream"/>
    /// is true and the server can stream, deltas arrive as they are recognised.
    /// </summary>
    IAsyncEnumerable<TranscriptionChunk> TranscribeAsync(
        TranscriptionRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class FlmServerClient(HttpClient http, HttpClient? transcriptionHttp = null) : IFlmServerClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Transcription has no server-side progress event: the response headers
    // only arrive when the whole file is done, which can take far longer than
    // the short timeout used for requests that must not hang.
    private readonly HttpClient _transcriptionHttp = transcriptionHttp ?? http;

    private FlmServerOptions _options = new();

    public FlmServerOptions Options => _options;

    /// <summary>
    /// Points subsequent requests at a new host/port. HttpClient's BaseAddress
    /// and Timeout are immutable after the first request, so requests use
    /// absolute URIs built from <see cref="FlmServerOptions"/> instead.
    /// </summary>
    public void Reconfigure(FlmServerOptions options) => _options = options;

    private Uri Endpoint(string path) => new(_options.BaseUri, path);

    /// <summary>
    /// A failure that means "the request did not produce a usable JSON answer":
    /// transport errors, client timeout, malformed or non-JSON bodies, and an
    /// invalid host. Caller cancellation is re-raised explicitly by callers.
    /// </summary>
    private static bool IsRequestFailure(Exception ex) =>
        ex is HttpRequestException
            or OperationCanceledException
            or JsonException
            or NotSupportedException
            or InvalidOperationException
            or UriFormatException;

    /// <summary>
    /// Probes whether the server is reachable and ready.
    /// </summary>
    /// <remarks>
    /// v1.0.14 does not serve <c>/health</c> even though the docs describe it, so
    /// reachability is taken from <c>/v1/version</c>, which every build answers.
    /// The status code is reported so a caller can still tell 503 (model loading)
    /// from 404 (wrong path). A 200 whose body is not JSON (e.g. another service
    /// on the port) is reported as not ready rather than throwing.
    /// </remarks>
    public async Task<HealthStatus?> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync(Endpoint("v1/version"), cancellationToken).ConfigureAwait(false);
            var statusCode = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                return new HealthStatus(false, null, statusCode);
            }

            try
            {
                var dto = await response.Content.ReadFromJsonAsync<VersionDto>(JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                return new HealthStatus(true, dto?.Version, statusCode);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return new HealthStatus(false, null, statusCode);
            }
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var dto = await http.GetFromJsonAsync<VersionDto>(
                Endpoint("v1/version"), JsonOptions, cancellationToken).ConfigureAwait(false);
            return dto?.Version;
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// Lists the models the server knows about.
    /// </summary>
    /// <param name="installedOnly">
    /// Accepted for API compatibility but has no effect on v1.0.14, which does
    /// not implement the <c>installed</c> filter or field. Installation state
    /// must come from <c>flm list</c>; use <see cref="ServerModelInfo.Capabilities"/>
    /// to tell model kinds apart.
    /// </param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<IReadOnlyList<ServerModelInfo>> GetModelsAsync(
        bool installedOnly = false,
        CancellationToken cancellationToken = default)
    {
        // Verified against v1.0.14: both /v1/models?installed=true and the
        // "installed" field return nothing useful, so the flag is ignored here
        // rather than silently returning the full catalogue under a misleading name.
        _ = installedOnly;
        var path = "v1/models";
        try
        {
            var dto = await http.GetFromJsonAsync<ModelListDto>(
                Endpoint(path), JsonOptions, cancellationToken).ConfigureAwait(false);
            return dto?.Data?.Select(MapModel).ToList() ?? [];
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [];
        }
    }

    /// <summary>
    /// Reads device load. The rich <c>/v1/flm/devices</c> endpoint only exists
    /// in newer FLM builds; v1.0.14 answers 404, so this falls back to
    /// <c>/api/npu/status</c>, which still reports availability and the number
    /// of active NPU requests. Utilization is then unknown rather than zero.
    /// </summary>
    public async Task<DeviceSnapshot?> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var rich = await http.GetAsync(
                Endpoint("v1/flm/devices"), cancellationToken).ConfigureAwait(false);
            if (rich.IsSuccessStatusCode)
            {
                DevicesDto? dto = null;
                try
                {
                    dto = await rich.Content.ReadFromJsonAsync<DevicesDto>(JsonOptions, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    // 200 但响应体不可解析：继续回退到 /api/npu/status。
                }

                if (dto is not null)
                {
                    var devices = dto.Devices?.Select(MapDevice).ToList() ?? [];
                    var npu = devices.FirstOrDefault(d =>
                        d.Device.Equals("npu", StringComparison.OrdinalIgnoreCase));

                    // A server can implement /v1/flm/devices yet return no NPU
                    // reading (all utilization fields null). In that case the
                    // older status endpoint still knows whether the NPU exists.
                    if (npu?.UtilizationPercent is not null)
                    {
                        return new DeviceSnapshot(
                            devices,
                            dto.SystemMemoryAvailableBytes,
                            dto.Server?.AcceleratorBusy ?? false,
                            dto.Server?.QueuedRequests ?? 0,
                            NpuAvailable: true);
                    }

                    var fallback = await TryReadNpuStatusAsync(cancellationToken).ConfigureAwait(false);
                    return new DeviceSnapshot(
                        devices,
                        dto.SystemMemoryAvailableBytes,
                        AcceleratorBusy: (dto.Server?.AcceleratorBusy ?? false) ||
                                         (fallback?.ActiveRequests ?? 0) > 0,
                        QueuedRequests: dto.Server?.QueuedRequests ?? 0,
                        NpuAvailable: fallback?.NpuAvailable ?? npu is not null,
                        ActiveRequests: fallback?.ActiveRequests ?? 0);
                }
            }

            // v1.0.14: no utilization endpoint, but NPU status is real.
            var status = await TryReadNpuStatusAsync(cancellationToken).ConfigureAwait(false);
            if (status is null)
            {
                return null;
            }

            return new DeviceSnapshot(
                [],
                null,
                AcceleratorBusy: status.ActiveRequests > 0,
                QueuedRequests: 0,
                NpuAvailable: status.NpuAvailable,
                ActiveRequests: status.ActiveRequests);
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<NpuStatusDto?> TryReadNpuStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await http.GetFromJsonAsync<NpuStatusDto>(
                Endpoint("api/npu/status"), JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public async Task<IReadOnlyList<LoadedModel>> GetRunningModelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var dto = await http.GetFromJsonAsync<PsDto>(
                Endpoint("api/ps"), JsonOptions, cancellationToken).ConfigureAwait(false);
            return dto?.Models?.Select(m => new LoadedModel(
                m.Name ?? m.Model ?? "unknown",
                m.Details?.Family,
                m.Details?.ParameterSize,
                m.Size ?? 0,
                m.ExpiresAt)).ToList() ?? [];
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [];
        }
    }

    public async IAsyncEnumerable<ChatStreamChunk> StreamChatAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var httpRequest = BuildJsonRequest("v1/chat/completions", request);
        using var response = await http.SendAsync(
            httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
            yield return ChatStreamChunk.Failed(error);
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        await foreach (var sse in SseReader.ReadAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (sse.Data is "[DONE]")
            {
                yield return ChatStreamChunk.Completed();
                yield break;
            }

            ChatChunkDto? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<ChatChunkDto>(sse.Data, JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            var choice = chunk?.Choices?.FirstOrDefault();
            if (choice?.Delta?.Content is { Length: > 0 } text)
            {
                yield return ChatStreamChunk.OfText(text);
            }

            if (choice?.Delta?.ReasoningContent is { Length: > 0 } reasoning)
            {
                yield return ChatStreamChunk.OfReasoning(reasoning);
            }

            if (choice?.FinishReason is { Length: > 0 } finish)
            {
                yield return ChatStreamChunk.Finished(finish);
            }

            if (chunk?.Usage is { } usage)
            {
                yield return ChatStreamChunk.Usage(usage.PromptTokens, usage.CompletionTokens);
            }
        }
    }

    public async Task<ChatCompletionResult> CompleteChatAsync(
        ChatRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpRequest = BuildJsonRequest("v1/chat/completions", request with { Stream = false });
            using var response = await http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
                return new ChatCompletionResult(false, error, null, null, null);
            }

            var dto = await response.Content.ReadFromJsonAsync<ChatChunkDto>(JsonOptions, cancellationToken).ConfigureAwait(false);
            var message = dto?.Choices?.FirstOrDefault()?.Message;
            return new ChatCompletionResult(
                true,
                message?.Content ?? string.Empty,
                message?.ReasoningContent,
                dto?.Usage?.PromptTokens,
                dto?.Usage?.CompletionTokens);
        }
        catch (Exception ex) when (IsRequestFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ChatCompletionResult(false, ex.Message, null, null, null);
        }
    }

    public async IAsyncEnumerable<TranscriptionChunk> TranscribeAsync(
        TranscriptionRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Hand-built multipart: FLM expects the shape curl sends, with a quoted
        // name/filename, the file part first, and the file typed as
        // application/octet-stream. System.Net.Http.MultipartFormDataContent
        // writes unquoted names and reorders the part headers, and the server
        // answers "Could not decode audio data" for it.
        //
        // 头名称与 boundary 是 ASCII；文件名与文本字段值（中文热词 prompt 等）
        // 用 UTF-8 写原始字节，与 curl 一致。文件部分流式从磁盘拷贝，不把整段
        // 音频读进内存。
        var boundary = "----FlmConsole" + Guid.NewGuid().ToString("N");
        var fileName = Path.GetFileName(request.FilePath);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            Endpoint("v1/audio/transcriptions"))
        {
            Content = new TranscriptionMultipartContent(boundary, request.FilePath, fileName, TextFields()),
        };

        using var response = await _transcriptionHttp.SendAsync(
            httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false);
            yield return TranscriptionChunk.Failed(error);
            yield break;
        }

        if (!request.Stream)
        {
            var raw = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var (wholeText, wholeRawText) = InterpretWholeBody(raw, request.ResponseFormat);
            yield return TranscriptionChunk.Final(wholeText, wholeRawText);
            yield break;
        }

        // 流式请求：服务端可能回退成整文件响应（模型不支持流式，或 Content-Type
        // 不是 text/event-stream）。那种情况按整文件读取并提取文本。
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await foreach (var chunk in ParseTranscriptionSseAsync(reader, cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }

            yield break;
        }

        // Content-Type 不是 event-stream：先读首行判断是 SSE（可能只是没设头）还是
        // 整文件。SSE 行以 data:/event:/: 开头，JSON/srt/vtt 不会。
        var firstLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (firstLine is null)
        {
            yield return TranscriptionChunk.Failed("服务端没有返回转写内容。");
            yield break;
        }

        if (firstLine.StartsWith("data:", StringComparison.Ordinal) ||
            firstLine.StartsWith("event:", StringComparison.Ordinal) ||
            firstLine.StartsWith(":", StringComparison.Ordinal))
        {
            using var replay = new PrefixedLineReader(firstLine, reader);
            await foreach (var chunk in ParseTranscriptionSseAsync(replay, cancellationToken).ConfigureAwait(false))
            {
                yield return chunk;
            }

            yield break;
        }

        var rest = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        var wholeBody = rest.Length == 0 ? firstLine : firstLine + "\n" + rest;
        var (text, rawText) = InterpretWholeBody(wholeBody, request.ResponseFormat);
        yield return TranscriptionChunk.Final(text, rawText);

        (string Name, string Value)[] TextFields()
        {
            var fields = new List<(string, string)>
            {
                ("model", request.Model),
                ("response_format", request.ResponseFormat),
            };

            if (!string.IsNullOrWhiteSpace(request.Language))
            {
                fields.Add(("language", request.Language));
            }

            if (!string.IsNullOrWhiteSpace(request.Prompt))
            {
                fields.Add(("prompt", request.Prompt));
            }

            if (request.Stream)
            {
                fields.Add(("stream", "true"));
                fields.Add(("chunk_size_ms",
                    request.ChunkSizeMs.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            return fields.ToArray();
        }
    }

    private static async IAsyncEnumerable<TranscriptionChunk> ParseTranscriptionSseAsync(
        TextReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var produced = false;
        var sawDone = false;

        await foreach (var sse in SseReader.ReadAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (sse.Data is "[DONE]")
            {
                sawDone = true;
                break;
            }

            TranscriptionEventDto? evt;
            try
            {
                evt = JsonSerializer.Deserialize<TranscriptionEventDto>(sse.Data, JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            switch (evt?.Type)
            {
                case "transcript.text.delta" when evt.Delta is { Length: > 0 } delta:
                    produced = true;
                    yield return TranscriptionChunk.Delta(delta);
                    break;

                case "transcript.text.done" when evt.Text is { Length: > 0 } finalText:
                    produced = true;
                    yield return TranscriptionChunk.Final(finalText);
                    break;
            }
        }

        if (sawDone)
        {
            yield return TranscriptionChunk.Completed();
        }

        if (!produced)
        {
            // 流式响应里没有任何文本时不能静默“完成”，否则 UI 会把空结果当成功。
            yield return TranscriptionChunk.Failed("服务端没有返回转写内容。");
        }
    }

    private static (string Text, string? RawText) InterpretWholeBody(string body, string responseFormat)
    {
        var text = responseFormat switch
        {
            "text" or "srt" or "vtt" => body,
            _ => TryExtractTranscriptionText(body) ?? body,
        };

        // json / verbose_json 保留原始响应体供导出；text/srt/vtt 本身就是导出内容。
        var rawText = responseFormat is "text" or "srt" or "vtt" ? null : body;
        return (text, rawText);
    }

    private static string? TryExtractTranscriptionText(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("text", out var text) &&
                   text.ValueKind == JsonValueKind.String
                ? text.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private HttpRequestMessage BuildJsonRequest<T>(string path, T payload) =>
        new(HttpMethod.Post, Endpoint(path))
        {
            Content = JsonContent.Create(payload, options: JsonOptions),
        };

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);

            // flm reports {"error": {"message": ..., "param": ...}} on 4xx.
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("message", out var message))
                {
                    var messageText = message.ValueKind == JsonValueKind.String
                        ? message.GetString() ?? body
                        : message.ToString();
                    var param = error.TryGetProperty("param", out var p) &&
                                p.ValueKind == JsonValueKind.String
                        ? p.GetString()
                        : null;
                    return param is null ? messageText : $"{messageText} ({param})";
                }

                if (error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString() ?? body;
                }
            }

            return body;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or OperationCanceledException)
        {
            // 调用方取消时重抛 OCE，不能伪装成 HTTP 错误字符串。
            cancellationToken.ThrowIfCancellationRequested();
            return $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
        }
    }

    private static ServerModelInfo MapModel(ModelDto dto) => new(
        dto.Id ?? "unknown",
        dto.Capabilities ?? [],
        dto.ContextLength ?? 0,
        // The field is documented but absent in v1.0.14; default to false and let
        // the CLI be the source of truth for what is on disk.
        dto.Installed ?? false,
        dto.Backend,
        dto.Device,
        dto.Architecture?.InputModalities ?? []);

    private static DeviceLoad MapDevice(DeviceDto dto) => new(
        dto.Device ?? "unknown",
        dto.Name,
        dto.UtilizationPercent,
        dto.OwnUtilizationPercent,
        dto.MemorySharedBytes,
        dto.MemoryDedicatedBytes);

    /// <summary>
    /// Streams the curl-shaped multipart body without buffering the audio file.
    /// Header names/boundary are ASCII; the filename and field values are UTF-8.
    /// </summary>
    private sealed class TranscriptionMultipartContent : HttpContent
    {
        private readonly string _filePath;
        private readonly byte[] _prefix;
        private readonly byte[] _suffix;

        public TranscriptionMultipartContent(
            string boundary,
            string filePath,
            string fileName,
            IReadOnlyList<(string Name, string Value)> fields)
        {
            _filePath = filePath;

            var prefix = new StringBuilder();
            prefix.Append("--").Append(boundary).Append("\r\n");
            prefix.Append("Content-Disposition: form-data; name=\"file\"; filename=\"")
                .Append(SanitizeHeaderValue(fileName)).Append("\"\r\n");
            prefix.Append("Content-Type: application/octet-stream\r\n\r\n");
            _prefix = Encoding.UTF8.GetBytes(prefix.ToString());

            var suffix = new StringBuilder();
            suffix.Append("\r\n");
            foreach (var (name, value) in fields)
            {
                suffix.Append("--").Append(boundary).Append("\r\n");
                suffix.Append("Content-Disposition: form-data; name=\"").Append(name).Append("\"\r\n\r\n");
                suffix.Append(value).Append("\r\n");
            }

            suffix.Append("--").Append(boundary).Append("--\r\n");
            _suffix = Encoding.UTF8.GetBytes(suffix.ToString());

            Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data");
            Headers.ContentType.Parameters.Add(new NameValueHeaderValue("boundary", boundary));
        }

        protected override bool TryComputeLength(out long length)
        {
            // 仍按流写出文件，但长度可以精确算出：prefix + 文件大小 + suffix。
            // 这样请求带 Content-Length，不依赖服务端支持 chunked 请求体。
            try
            {
                length = _prefix.Length + new FileInfo(_filePath).Length + _suffix.Length;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or ArgumentException or NotSupportedException)
            {
                length = 0;
                return false;
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken)
        {
            await stream.WriteAsync(_prefix, cancellationToken).ConfigureAwait(false);

            await using (var file = new FileStream(
                             _filePath,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.Read,
                             bufferSize: 81920,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await file.CopyToAsync(stream, 81920, cancellationToken).ConfigureAwait(false);
            }

            await stream.WriteAsync(_suffix, cancellationToken).ConfigureAwait(false);
        }

        private static string SanitizeHeaderValue(string value) =>
            value.Replace("\"", string.Empty, StringComparison.Ordinal)
                .Replace("\r", string.Empty, StringComparison.Ordinal)
                .Replace("\n", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Replays a line already consumed for sniffing, then delegates to the real
    /// reader. Only <see cref="ReadLineAsync(CancellationToken)"/> is needed by
    /// <see cref="SseReader"/>.
    /// </summary>
    private sealed class PrefixedLineReader(string firstLine, TextReader inner) : TextReader
    {
        private bool _firstLinePending = true;

        public override string? ReadLine()
        {
            if (_firstLinePending)
            {
                _firstLinePending = false;
                return firstLine;
            }

            return inner.ReadLine();
        }

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            if (_firstLinePending)
            {
                _firstLinePending = false;
                return ValueTask.FromResult<string?>(firstLine);
            }

            return inner.ReadLineAsync(cancellationToken);
        }
    }

    // ---- response DTOs ----

    private sealed class VersionDto
    {
        [JsonPropertyName("version")] public string? Version { get; init; }
    }

    private sealed class ModelListDto
    {
        [JsonPropertyName("data")] public List<ModelDto>? Data { get; init; }
    }

    private sealed class ModelDto
    {
        [JsonPropertyName("id")] public string? Id { get; init; }
        [JsonPropertyName("capabilities")] public List<string>? Capabilities { get; init; }
        [JsonPropertyName("architecture")] public ArchitectureDto? Architecture { get; init; }
        [JsonPropertyName("context_length")] public int? ContextLength { get; init; }
        [JsonPropertyName("installed")] public bool? Installed { get; init; }
        [JsonPropertyName("backend")] public string? Backend { get; init; }
        [JsonPropertyName("device")] public string? Device { get; init; }
    }

    private sealed class ArchitectureDto
    {
        [JsonPropertyName("input_modalities")] public List<string>? InputModalities { get; init; }
    }

    private sealed class NpuStatusDto
    {
        [JsonPropertyName("npu_available")] public bool NpuAvailable { get; init; }
        [JsonPropertyName("active_requests")] public int ActiveRequests { get; init; }
    }

    private sealed class DevicesDto
    {
        [JsonPropertyName("devices")] public List<DeviceDto>? Devices { get; init; }
        [JsonPropertyName("system_memory_available_bytes")] public long? SystemMemoryAvailableBytes { get; init; }
        [JsonPropertyName("server")] public ServerLoadDto? Server { get; init; }
    }

    private sealed class ServerLoadDto
    {
        [JsonPropertyName("accelerator_busy")] public bool? AcceleratorBusy { get; init; }
        [JsonPropertyName("queued_requests")] public int? QueuedRequests { get; init; }
    }

    private sealed class DeviceDto
    {
        [JsonPropertyName("device")] public string? Device { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("utilization_percent")] public double? UtilizationPercent { get; init; }
        [JsonPropertyName("own_utilization_percent")] public double? OwnUtilizationPercent { get; init; }
        [JsonPropertyName("memory_shared_bytes")] public long? MemorySharedBytes { get; init; }
        [JsonPropertyName("memory_dedicated_bytes")] public long? MemoryDedicatedBytes { get; init; }
    }

    private sealed class PsDto
    {
        [JsonPropertyName("models")] public List<PsModelDto>? Models { get; init; }
    }

    private sealed class PsModelDto
    {
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("model")] public string? Model { get; init; }
        [JsonPropertyName("size")] public long? Size { get; init; }
        [JsonPropertyName("expires_at")] public string? ExpiresAt { get; init; }
        [JsonPropertyName("details")] public DetailsDto? Details { get; init; }
    }

    private sealed class DetailsDto
    {
        [JsonPropertyName("family")] public string? Family { get; init; }
        [JsonPropertyName("parameter_size")] public string? ParameterSize { get; init; }
    }

    private sealed class ChatChunkDto
    {
        [JsonPropertyName("choices")] public List<ChoiceDto>? Choices { get; init; }
        [JsonPropertyName("usage")] public UsageDto? Usage { get; init; }
    }

    private sealed class ChoiceDto
    {
        [JsonPropertyName("delta")] public DeltaDto? Delta { get; init; }
        [JsonPropertyName("message")] public DeltaDto? Message { get; init; }
        [JsonPropertyName("finish_reason")] public string? FinishReason { get; init; }
    }

    private sealed class DeltaDto
    {
        [JsonPropertyName("content")] public string? Content { get; init; }
        [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; init; }
    }

    private sealed class UsageDto
    {
        [JsonPropertyName("prompt_tokens")] public int? PromptTokens { get; init; }
        [JsonPropertyName("completion_tokens")] public int? CompletionTokens { get; init; }
    }

    private sealed class TranscriptionEventDto
    {
        [JsonPropertyName("type")] public string? Type { get; init; }
        [JsonPropertyName("delta")] public string? Delta { get; init; }
        [JsonPropertyName("text")] public string? Text { get; init; }
    }
}
