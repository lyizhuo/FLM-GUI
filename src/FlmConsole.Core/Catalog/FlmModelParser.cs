using System.Text.Json;
using System.Text.Json.Serialization;
using FlmConsole.Core.Models;

namespace FlmConsole.Core.Catalog;

/// <summary>
/// Parses <c>flm list --json</c> output into <see cref="FlmModel"/> values.
/// </summary>
public static class FlmModelParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>
    /// Parses the JSON document returned by <c>flm list --json</c>.
    /// Returns an empty list when the payload is empty or malformed, because a
    /// stale or truncated listing must never crash the model view.
    /// </summary>
    public static IReadOnlyList<FlmModel> ParseList(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        // flm may prefix warnings before the JSON body; start at the first '{'.
        var start = json.IndexOf('{');
        if (start < 0)
        {
            return [];
        }

        ListDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ListDto>(json[start..], JsonOptions);
        }
        catch (JsonException)
        {
            return [];
        }

        if (dto?.Models is null)
        {
            return [];
        }

        var models = new List<FlmModel>(dto.Models.Count);
        foreach (var entry in dto.Models)
        {
            var model = Map(entry);
            if (model is not null && !IsPlaceholder(model))
            {
                models.Add(model);
            }
        }

        return models;
    }

    /// <summary>
    /// <c>model-faker</c> is FLM's internal placeholder for "no model selected".
    /// It is not a downloadable package, so it never belongs in a listing.
    /// </summary>
    private static bool IsPlaceholder(FlmModel model) =>
        model.Tag.Equals("model-faker", StringComparison.OrdinalIgnoreCase);

    private static FlmModel? Map(ModelDto dto)
    {
        // "model" and "name" both carry the tag; prefer the explicit one.
        var tag = FirstNonEmpty(dto.Model, dto.Name);
        if (tag is null)
        {
            return null;
        }

        var kind = ClassifyKind(dto);
        var family = dto.Details?.Family ?? string.Empty;
        var isAsr = dto.Asr is true;

        return new FlmModel
        {
            Tag = tag,
            Name = dto.Name ?? tag,
            Kind = kind,
            Parameters = dto.Details?.ParameterSize ?? string.Empty,
            SizeBytes = dto.Size ?? 0,
            ContextLength = dto.DefaultContextLength ?? 0,
            Family = family,
            Lab = ModelLab.Resolve(tag, family),
            Quantization = dto.Details?.QuantizationLevel ?? string.Empty,
            Thinks = dto.Details?.Think is true,
            IsVision = dto.Vlm is true,
            IsSpeechRecognition = isAsr,
            // Only the Qwen3-ASR engine streams; see rest_handler.cpp.
            SupportsStreamingTranscription = isAsr && family.Equals("r2t2", StringComparison.OrdinalIgnoreCase),
            Backend = dto.Backend ?? "flm",
            MinimumFlmVersion = dto.FlmMinVersion ?? string.Empty,
            Files = dto.Files ?? [],
            BaseModel = string.IsNullOrWhiteSpace(dto.BaseModel) ? null : dto.BaseModel,
            Labels = dto.Label ?? [],
            IsInstalled = dto.Installed is true,
            FootprintGb = dto.Footprint,
        };
    }

    private static FlmModelKind ClassifyKind(ModelDto dto)
    {
        var family = dto.Details?.Family ?? string.Empty;

        if (family.Contains("embed", StringComparison.OrdinalIgnoreCase))
        {
            return FlmModelKind.Embedding;
        }

        if (family.Equals("d3", StringComparison.OrdinalIgnoreCase) ||
            (dto.Label?.Any(l => l.Contains("decision", StringComparison.OrdinalIgnoreCase)) ?? false))
        {
            return FlmModelKind.Decision;
        }

        // A transcription-only model is ASR; multimodal audio models (gemma4)
        // keep their VLM classification because they also answer chat.
        if (dto.Asr is true && !string.IsNullOrEmpty(family) && !family.StartsWith("gemma4", StringComparison.OrdinalIgnoreCase)
            && !family.StartsWith("nemotron", StringComparison.OrdinalIgnoreCase))
        {
            return FlmModelKind.Asr;
        }

        return dto.Vlm is true ? FlmModelKind.Vlm : FlmModelKind.Llm;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    // ---- DTOs mirroring flm's JSON ----

    private sealed class ListDto
    {
        [JsonPropertyName("models")]
        public List<ModelDto>? Models { get; init; }
    }

    private sealed class ModelDto
    {
        [JsonPropertyName("model")]
        public string? Model { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("size")]
        public long? Size { get; init; }

        [JsonPropertyName("default_context_length")]
        public int? DefaultContextLength { get; init; }

        [JsonPropertyName("installed")]
        public bool? Installed { get; init; }

        [JsonPropertyName("vlm")]
        public bool? Vlm { get; init; }

        [JsonPropertyName("asr")]
        public bool? Asr { get; init; }

        [JsonPropertyName("backend")]
        public string? Backend { get; init; }

        [JsonPropertyName("flm_min_version")]
        public string? FlmMinVersion { get; init; }

        [JsonPropertyName("files")]
        public List<string>? Files { get; init; }

        [JsonPropertyName("label")]
        public List<string>? Label { get; init; }

        [JsonPropertyName("base_model")]
        public string? BaseModel { get; init; }

        [JsonPropertyName("footprint")]
        public double? Footprint { get; init; }

        [JsonPropertyName("details")]
        public DetailsDto? Details { get; init; }
    }

    private sealed class DetailsDto
    {
        [JsonPropertyName("family")]
        public string? Family { get; init; }

        [JsonPropertyName("parameter_size")]
        public string? ParameterSize { get; init; }

        [JsonPropertyName("quantization_level")]
        public string? QuantizationLevel { get; init; }

        [JsonPropertyName("think")]
        public bool? Think { get; init; }
    }
}
