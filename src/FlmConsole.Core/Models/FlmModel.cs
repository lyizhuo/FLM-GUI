namespace FlmConsole.Core.Models;

/// <summary>
/// A model package as described by the FLM catalog (<c>model_list.json</c>),
/// optionally merged with local installation state.
/// </summary>
public sealed record FlmModel
{
    /// <summary>The tag used on the command line and in API calls, e.g. <c>qwen3.5:4b</c>.</summary>
    public required string Tag { get; init; }

    /// <summary>The package folder name, e.g. <c>Qwen3.5-4B-NPU2</c>.</summary>
    public string Name { get; init; } = string.Empty;

    public FlmModelKind Kind { get; init; }

    /// <summary>Parameter count as the catalog states it, e.g. <c>4B</c> or <c>35B-A3B</c>.</summary>
    public string Parameters { get; init; } = string.Empty;

    /// <summary>Approximate download size in bytes.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Default context length in tokens.</summary>
    public int ContextLength { get; init; }

    /// <summary>Model family from <c>details.family</c>, e.g. <c>qwen3.5</c>.</summary>
    public string Family { get; init; } = string.Empty;

    /// <summary>The publishing organisation, derived from the family or tag.</summary>
    public string Lab { get; init; } = "Other";

    public string Quantization { get; init; } = string.Empty;

    /// <summary>Whether the catalog marks this model as able to reason before answering.</summary>
    public bool Thinks { get; init; }

    public bool IsVision { get; init; }

    public bool IsSpeechRecognition { get; init; }

    /// <summary>
    /// Whether the server can stream this model's transcript.
    /// Verified against <c>rest_handler.cpp</c>: only the Qwen3-ASR engine
    /// (r2t2) implements <c>transcribe_streaming</c>, so Whisper is whole-file
    /// even though the catalog tags it <c>realtime-transcription</c>.
    /// </summary>
    public bool SupportsStreamingTranscription { get; init; }

    public string Backend { get; init; } = "flm";

    /// <summary>Minimum FLM version that can run this package.</summary>
    public string MinimumFlmVersion { get; init; } = string.Empty;

    /// <summary>Files the pull manifest expects.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>The tag this model builds on, if any.</summary>
    public string? BaseModel { get; init; }

    /// <summary>Capability labels from the catalog, e.g. <c>vision</c>, <c>tool-calling</c>.</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>True when the package and any required base are present locally.</summary>
    public bool IsInstalled { get; init; }

    /// <summary>Approximate resident memory in GB, when the catalog states it.</summary>
    public double? FootprintGb { get; init; }

    public bool HasLabel(string label) =>
        Labels.Contains(label, StringComparer.OrdinalIgnoreCase);

    public string SizeDisplay => SizeBytes switch
    {
        <= 0 => "—",
        < 1_000_000_000 => $"{SizeBytes / 1_000_000d:0} MB",
        _ => $"{SizeBytes / 1_000_000_000d:0.0} GB",
    };

    public string ContextDisplay => ContextLength switch
    {
        <= 0 => "—",
        _ when ContextLength % 1024 == 0 => $"{ContextLength / 1024}K",
        _ => $"{ContextLength / 1000d:0.#}K",
    };
}

public enum FlmModelKind
{
    Llm,
    Vlm,
    Asr,
    Embedding,
    Decision,
}
