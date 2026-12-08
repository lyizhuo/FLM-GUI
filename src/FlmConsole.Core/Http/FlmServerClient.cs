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

    public Uri BaseUri => new($"http://{Host}:{Port}");

    public string ApiBaseUrl => $"{BaseUri}v1";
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
    /// Probes whether the server is reachable.
    /// </summary>
    /// <remarks>
    /// v1.0.14 does not serve <c>/health</c> even though the docs describe it, so
    /// reachability is taken from <c>/v1/version</c>, which every build answers.
    /// The status code is reported so a caller can still tell 503 (model loading)
    /// from 404 (wrong path).
    /// </remarks>
    public async Task<HealthStatus?> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync(Endpoint("v1/version"), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new HealthStatus(false, null, (int)response.StatusCode);
            }

            var dto = await response.Content.ReadFromJsonAsync<VersionDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            return new HealthStatus(true, dto?.Version, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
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
                var dto = await rich.Content.ReadFromJsonAsync<DevicesDto>(JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                if (dto is not null)
                {
                    return new DeviceSnapshot(
                        dto.Devices?.Select(MapDevice).ToList() ?? [],
                        dto.SystemMemoryAvailableBytes,
                        dto.Server?.AcceleratorBusy ?? false,
                        dto.Server?.QueuedRequests ?? 0);
                }
            }

            // v1.0.14: no utilization endpoint, but NPU status is real.
            var status = await http.GetFromJsonAsync<NpuStatusDto>(
                Endpoint("api/npu/status"), JsonOptions, cancellationToken).ConfigureAwait(false);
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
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
        using var httpRequest = BuildJsonRequest("v1/chat/completions", request with { Stream = false });

        try
        {
            using var response = await http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ChatCompletionResult(false, await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false), null, null, null);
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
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
        var boundary = "----FlmConsole" + Guid.NewGuid().ToString("N");
        var fileName = Path.GetFileName(request.FilePath);

        var body = new MemoryStream();
        void WriteAscii(string text)
        {
            var buffer = System.Text.Encoding.ASCII.GetBytes(text);
            body.Write(buffer, 0, buffer.Length);
        }

        WriteAscii("--" + boundary + "\r\n");
        WriteAscii("Content-Disposition: form-data; name=\"file\"; filename=\""
                   + fileName + "\"\r\n");
        WriteAscii("Content-Type: application/octet-stream\r\n\r\n");

        {
            // Buffered before sending so the whole body is assembled in order and
            // the file handle is released before the request starts.
            using var fileStream = File.OpenRead(request.FilePath);
            await fileStream.CopyToAsync(body, cancellationToken).ConfigureAwait(false);
        }

        WriteAscii("\r\n");

        foreach (var field in TextFields())
        {
            WriteAscii("--" + boundary + "\r\n");
            WriteAscii("Content-Disposition: form-data; name=\"" + field.Name + "\"\r\n\r\n");
            WriteAscii(field.Value);
            WriteAscii("\r\n");
        }

        WriteAscii("--" + boundary + "--\r\n");

        using var content = new ByteArrayContent(body.ToArray());
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("multipart/form-data");
        content.Headers.ContentType.Parameters.Add(
            new System.Net.Http.Headers.NameValueHeaderValue("boundary", boundary));

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, Endpoint("v1/audio/transcriptions"))
        {
            Content = content,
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
            var text = request.ResponseFormat switch
            {
                "text" => raw,
                _ => TryExtractTranscriptionText(raw) ?? raw,
            };
            yield return TranscriptionChunk.Final(text);
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);

        await foreach (var sse in SseReader.ReadAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            if (sse.Data is "[DONE]")
            {
                yield return TranscriptionChunk.Completed();
                yield break;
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
                    yield return TranscriptionChunk.Delta(delta);
                    break;

                case "transcript.text.done" when evt.Text is { Length: > 0 } finalText:
                    yield return TranscriptionChunk.Final(finalText);
                    break;
            }
        }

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

    private static string? TryExtractTranscriptionText(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("text", out var text) ? text.GetString() : null;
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
                    var param = error.TryGetProperty("param", out var p) ? p.GetString() : null;
                    return param is null ? message.GetString() ?? body : $"{message.GetString()} ({param})";
                }

                if (error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString() ?? body;
                }
            }

            return body;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or TaskCanceledException)
        {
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

    // ---- response DTOs ----

    private sealed class HealthDto
    {
        [JsonPropertyName("status")] public string? Status { get; init; }
        [JsonPropertyName("model")] public string? Model { get; init; }
    }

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
