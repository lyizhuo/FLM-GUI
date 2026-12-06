namespace FlmConsole.Core.Catalog;

/// <summary>
/// Maps a model family or tag to the organisation that published it.
/// </summary>
/// <remarks>
/// The catalog's HuggingFace URLs all point at the FastFlowLM conversion repos,
/// so the upstream lab has to come from the model family. Some NVIDIA models
/// reuse Google's <c>gemma4e</c> inference engine, so a tag prefix takes
/// precedence over the family to avoid mislabelling them.
/// </remarks>
public static class ModelLab
{
    private static readonly (string Prefix, string Lab)[] PrefixRules =
    [
        ("nemotron", "NVIDIA"),
        ("inkling", "FastFlowLM"),
        ("d3:", "FastFlowLM"),
        ("r2t2", "NetEase Youdao"),
        ("qwen", "Alibaba"),
        ("gemma", "Google"),
        ("embed-gemma", "Google"),
        ("llama", "Meta"),
        ("gpt-oss", "OpenAI"),
        ("whisper", "OpenAI"),
        ("phi", "Microsoft"),
        ("lfm", "Liquid AI"),
        ("deepseek", "DeepSeek"),
        ("minicpm", "OpenBMB"),
        ("glm", "Zhipu"),
        ("internlm", "Shanghai AI Lab"),
    ];

    private static readonly Dictionary<string, string> FamilyRules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["whisper-v3"] = "OpenAI",
        ["gpt-oss"] = "OpenAI",
        ["gemma3"] = "Google",
        ["gemma3-text"] = "Google",
        ["gemma4e"] = "Google",
        ["gemma4-12b"] = "Google",
        ["gemma4e-dflash"] = "Google",
        ["gemma4e-flash"] = "Google",
        ["gemma4e-dflash-flash"] = "Google",
        ["embed-gemma"] = "Google",
        ["llama3"] = "Meta",
        ["phi4"] = "Microsoft",
        ["lfm2"] = "Liquid AI",
        ["lfm2.5"] = "Liquid AI",
        ["deepseek-r1"] = "DeepSeek",
        ["r2t2"] = "NetEase Youdao",
        ["d3"] = "FastFlowLM",
        ["inkling-2"] = "FastFlowLM",
        ["nemotron-h"] = "NVIDIA",
    };

    /// <summary>
    /// Resolves the publishing organisation for a model.
    /// </summary>
    /// <param name="tag">The full tag, e.g. <c>nemotron3.5-bolt:e4b</c>.</param>
    /// <param name="family">The catalog family, e.g. <c>gemma4e</c>.</param>
    public static string Resolve(string tag, string family)
    {
        foreach (var (prefix, lab) in PrefixRules)
        {
            if (tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return lab;
            }
        }

        return FamilyRules.TryGetValue(family, out var familyLab) ? familyLab : "Other";
    }
}
