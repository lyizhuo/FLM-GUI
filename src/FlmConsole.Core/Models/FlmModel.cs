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

    /// <summary>
    /// A dedicated single-turn model: every request starts from a clean KV
    /// state and FLM rejects any request that carries an assistant message.
    /// The translation models carry both labels.
    /// </summary>
    public bool IsSingleTurn => HasLabel("single-turn");

    /// <summary>
    /// A dedicated translation model (Hy-MT2/Hy-MT3). It belongs on the
    /// translation page, never in the chat model picker.
    /// </summary>
    public bool IsTranslation => HasLabel("translation");

    // The MB format rounds to whole megabytes, so values close to a gigabyte
    // would print "1000 MB"; switch to GB before that rounding point.
    private const long SizeGbThresholdBytes = 999_500_000;

    public string SizeDisplay => SizeBytes switch
    {
        <= 0 => "—",
        < SizeGbThresholdBytes => $"{SizeBytes / 1_000_000d:0} MB",
        _ => $"{SizeBytes / 1_000_000_000d:0.0} GB",
    };

    public string ContextDisplay => ContextLength switch
    {
        <= 0 => "—",
        >= 1_048_576 => FormatMillions(ContextLength),
        _ when ContextLength % 1024 == 0 => $"{ContextLength / 1024}K",
        _ => $"{ContextLength / 1000d:0.#}K",
    };

    private static string FormatMillions(int contextLength) => contextLength % 1_048_576 == 0
        ? $"{contextLength / 1_048_576}M"
        : $"{contextLength / 1_000_000d:0.#}M";

    /// <summary>
    /// Value equality: the label and file lists are part of the model's
    /// identity, so two records built from the same catalog entry must compare
    /// equal even though their lists are different instances.
    /// </summary>
    public bool Equals(FlmModel? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        var files = Files ?? Array.Empty<string>();
        var labels = Labels ?? Array.Empty<string>();
        var otherFiles = other.Files ?? Array.Empty<string>();
        var otherLabels = other.Labels ?? Array.Empty<string>();

        return
               string.Equals(Tag, other.Tag, StringComparison.Ordinal) &&
               string.Equals(Name, other.Name, StringComparison.Ordinal) &&
               Kind == other.Kind &&
               string.Equals(Parameters, other.Parameters, StringComparison.Ordinal) &&
               SizeBytes == other.SizeBytes &&
               ContextLength == other.ContextLength &&
               string.Equals(Family, other.Family, StringComparison.Ordinal) &&
               string.Equals(Lab, other.Lab, StringComparison.Ordinal) &&
               string.Equals(Quantization, other.Quantization, StringComparison.Ordinal) &&
               Thinks == other.Thinks &&
               IsVision == other.IsVision &&
               IsSpeechRecognition == other.IsSpeechRecognition &&
               SupportsStreamingTranscription == other.SupportsStreamingTranscription &&
               string.Equals(Backend, other.Backend, StringComparison.Ordinal) &&
               string.Equals(MinimumFlmVersion, other.MinimumFlmVersion, StringComparison.Ordinal) &&
               files.SequenceEqual(otherFiles) &&
               string.Equals(BaseModel, other.BaseModel, StringComparison.Ordinal) &&
               labels.SequenceEqual(otherLabels) &&
               IsInstalled == other.IsInstalled &&
               FootprintGb == other.FootprintGb;
    }

    public override int GetHashCode()
    {
        var files = Files ?? Array.Empty<string>();
        var labels = Labels ?? Array.Empty<string>();
        var hash = new HashCode();
        hash.Add(Tag, StringComparer.Ordinal);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Kind);
        hash.Add(Parameters, StringComparer.Ordinal);
        hash.Add(SizeBytes);
        hash.Add(ContextLength);
        hash.Add(Family, StringComparer.Ordinal);
        hash.Add(Lab, StringComparer.Ordinal);
        hash.Add(Quantization, StringComparer.Ordinal);
        hash.Add(Thinks);
        hash.Add(IsVision);
        hash.Add(IsSpeechRecognition);
        hash.Add(SupportsStreamingTranscription);
        hash.Add(Backend, StringComparer.Ordinal);
        hash.Add(MinimumFlmVersion, StringComparer.Ordinal);
        hash.Add(files.Count);
        foreach (var file in files)
        {
            hash.Add(file, StringComparer.Ordinal);
        }

        hash.Add(BaseModel, StringComparer.Ordinal);
        hash.Add(labels.Count);
        foreach (var label in labels)
        {
            hash.Add(label, StringComparer.Ordinal);
        }

        hash.Add(IsInstalled);
        hash.Add(FootprintGb);
        return hash.ToHashCode();
    }
}

public enum FlmModelKind
{
    // Explicit numbers: the enum may be persisted or compared by value, so
    // inserting a member must not renumber the existing kinds.
    Llm = 0,
    Vlm = 1,
    Asr = 2,
    Embedding = 3,
    Decision = 4,
}
