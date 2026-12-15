using System.Text.Json.Serialization;

namespace FlmConsole.Core.Http;

// ---------------------------------------------------------------- requests

/// <summary>
/// A <c>/v1/chat/completions</c> request.
/// </summary>
/// <remarks>
/// Sampling fields mirror what FLM actually reads. <c>stop</c> and
/// <c>logit_bias</c> are deliberately absent: the server ignores them silently,
/// so exposing them would let a user believe a setting took effect.
/// </remarks>
public sealed record ChatRequest
{
    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("messages")]
    public required IReadOnlyList<ChatMessage> Messages { get; init; }

    [JsonPropertyName("stream")]
    public bool Stream { get; init; } = true;

    /// <summary>
    /// Asks FLM to append a final chunk carrying token usage. Without it a
    /// streaming reply never reports prompt/completion counts, so the chat page
    /// could not show tokens or tok/s.
    /// </summary>
    [JsonPropertyName("stream_options")]
    public ChatStreamOptions? StreamOptions { get; init; }

    [JsonPropertyName("temperature")]
    public double? Temperature { get; init; }

    [JsonPropertyName("top_p")]
    public double? TopP { get; init; }

    /// <summary>FLM extension: sample among the N most likely tokens.</summary>
    [JsonPropertyName("top_k")]
    public int? TopK { get; init; }

    /// <summary>FLM extension: discard tokens below this fraction of the top probability.</summary>
    [JsonPropertyName("min_p")]
    public double? MinP { get; init; }

    [JsonPropertyName("presence_penalty")]
    public double? PresencePenalty { get; init; }

    [JsonPropertyName("frequency_penalty")]
    public double? FrequencyPenalty { get; init; }

    /// <summary>FLM extension.</summary>
    [JsonPropertyName("repetition_penalty")]
    public double? RepetitionPenalty { get; init; }

    [JsonPropertyName("max_tokens")]
    public int? MaxTokens { get; init; }

    [JsonPropertyName("seed")]
    public int? Seed { get; init; }

    /// <summary>OpenAI reasoning level; <c>none</c> turns thinking off.</summary>
    [JsonPropertyName("reasoning_effort")]
    public string? ReasoningEffort { get; init; }

    [JsonPropertyName("think")]
    public bool? Think { get; init; }
}

public sealed record ChatStreamOptions
{
    [JsonPropertyName("include_usage")]
    public bool IncludeUsage { get; init; }
}

public sealed record ChatMessage
{
    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("content")]
    public required string Content { get; init; }
}

/// <summary>
/// A <c>/v1/audio/transcriptions</c> request.
/// </summary>
public sealed record TranscriptionRequest
{
    public required string FilePath { get; init; }

    public required string Model { get; init; }

    /// <summary><c>json</c>, <c>text</c>, <c>verbose_json</c>, <c>srt</c> or <c>vtt</c>.</summary>
    public string ResponseFormat { get; init; } = "json";

    /// <summary>Language name or ISO 639-1 code; empty means auto-detect.</summary>
    public string? Language { get; init; }

    /// <summary>Context or hot words.</summary>
    public string? Prompt { get; init; }

    /// <summary>
    /// OpenAI's <c>stream</c> flag. Only the R2T2 engine honours it; Whisper
    /// ignores it and answers with the whole transcript.
    /// </summary>
    public bool Stream { get; init; }

    public int ChunkSizeMs { get; init; } = 1000;
}

// ---------------------------------------------------------------- results

/// <summary>
/// Reachability of a running server. v1.0.14 has no <c>/health</c> endpoint, so
/// the probe uses <c>/v1/version</c> and this carries the reported FLM version.
/// </summary>
public sealed record HealthStatus(bool IsReady, string? Version, int StatusCode);

public sealed record ServerModelInfo(
    string Id,
    IReadOnlyList<string> Capabilities,
    int ContextLength,
    bool Installed,
    string? Backend,
    string? Device,
    IReadOnlyList<string> InputModalities)
{
    /// <summary>
    /// True for a speech-to-text entry: it takes audio and offers no text input,
    /// which is how a transcription-only model differs from a multimodal chat
    /// model that also accepts audio.
    /// </summary>
    public bool IsTranscriptionOnly =>
        InputModalities.Contains("audio") && !InputModalities.Contains("text");
}

public sealed record DeviceLoad(
    string Device,
    string? Name,
    double? UtilizationPercent,
    double? OwnUtilizationPercent,
    long? MemorySharedBytes,
    long? MemoryDedicatedBytes);

public sealed record DeviceSnapshot(
    IReadOnlyList<DeviceLoad> Devices,
    long? SystemMemoryAvailableBytes,
    bool AcceleratorBusy,
    int QueuedRequests,
    bool NpuAvailable = false,
    int ActiveRequests = 0)
{
    public DeviceLoad? Npu => Devices.FirstOrDefault(d => d.Device.Equals("npu", StringComparison.OrdinalIgnoreCase));

    public DeviceLoad? Gpu => Devices.FirstOrDefault(d => d.Device.Equals("gpu", StringComparison.OrdinalIgnoreCase));
}

public sealed record LoadedModel(
    string Name,
    string? Family,
    string? ParameterSize,
    long SizeBytes,
    string? ExpiresAt);

/// <summary>
/// One step of a streamed chat completion.
/// </summary>
public sealed record ChatStreamChunk(ChatChunkKind Kind, string? Text = null, string? FinishReason = null,
    int? PromptTokens = null, int? CompletionTokens = null)
{
    public static ChatStreamChunk OfText(string text) => new(ChatChunkKind.Text, text);

    public static ChatStreamChunk OfReasoning(string text) => new(ChatChunkKind.Reasoning, text);

    public static ChatStreamChunk Finished(string reason) => new(ChatChunkKind.Finished, FinishReason: reason);

    public static ChatStreamChunk Usage(int? prompt, int? completion) =>
        new(ChatChunkKind.Usage, PromptTokens: prompt, CompletionTokens: completion);

    public static ChatStreamChunk Completed() => new(ChatChunkKind.Completed);

    public static ChatStreamChunk Failed(string error) => new(ChatChunkKind.Error, error);
}

public enum ChatChunkKind
{
    Text,
    Reasoning,
    Finished,
    Usage,
    Completed,
    Error,
}

public sealed record ChatCompletionResult(bool Success, string Content, string? Reasoning, int? PromptTokens, int? CompletionTokens);

/// <summary>
/// One step of a transcription. <see cref="RawText"/> carries the server's raw
/// response body when the caller asked for a JSON format and the response was
/// not streamed, so exports can keep the original JSON.
/// </summary>
public sealed record TranscriptionChunk(
    TranscriptionChunkKind Kind,
    string Text = "",
    string? RawText = null)
{
    public static TranscriptionChunk Delta(string text) => new(TranscriptionChunkKind.Delta, text);

    public static TranscriptionChunk Final(string text, string? rawText = null) =>
        new(TranscriptionChunkKind.Final, text, rawText);

    public static TranscriptionChunk Completed() => new(TranscriptionChunkKind.Completed);

    public static TranscriptionChunk Failed(string error) => new(TranscriptionChunkKind.Error, error);
}

public enum TranscriptionChunkKind
{
    Delta,
    Final,
    Completed,
    Error,
}
