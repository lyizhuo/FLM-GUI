using FlmConsole.Core.Models;

namespace FlmConsole.Core.Translation;

/// <summary>
/// A target language as the Hy-MT models name it. The official prompt guide
/// requires the full English language name, not a code.
/// </summary>
public sealed record TranslationLanguage(string EnglishName, string ChineseName, string Abbreviation)
{
    public string DisplayName => $"{ChineseName}（{EnglishName}）";

    public override string ToString() => DisplayName;
}

/// <summary>
/// The language table published with Hy-MT3, plus the smaller Hy-MT2 subset.
/// </summary>
public static class TranslationLanguageCatalog
{
    /// <summary>
    /// The exact 102-language table from the Hy-MT3 model card.
    /// </summary>
    public static IReadOnlyList<TranslationLanguage> All { get; } =
    [
        new("Chinese", "中文", "zh"),
        new("Traditional Chinese", "繁体中文", "zh-TR"),
        new("English", "英语", "en"),
        new("Japanese", "日语", "ja"),
        new("Korean", "韩语", "ko"),
        new("French", "法语", "fr"),
        new("German", "德语", "de"),
        new("Spanish", "西班牙语", "es"),
        new("Portuguese", "葡萄牙语", "pt"),
        new("Russian", "俄语", "ru"),
        new("Arabic", "阿拉伯语", "ar"),
        new("Italian", "意大利语", "it"),
        new("Dutch", "荷兰语", "nl"),
        new("Polish", "波兰语", "pl"),
        new("Czech", "捷克语", "cs"),
        new("Turkish", "土耳其语", "tr"),
        new("Thai", "泰语", "th"),
        new("Vietnamese", "越南语", "vi"),
        new("Malay", "马来语", "ms"),
        new("Indonesian", "印尼语", "id"),
        new("Filipino", "菲律宾语", "tl"),
        new("Hindi", "印地语", "hi"),
        new("Bengali", "孟加拉语", "bn"),
        new("Urdu", "乌尔都语", "ur"),
        new("Persian", "波斯语", "fa"),
        new("Hebrew", "希伯来语", "he"),
        new("Khmer", "高棉语", "km"),
        new("Burmese", "缅甸语", "my"),
        new("Gujarati", "古吉拉特语", "gu"),
        new("Telugu", "泰卢固语", "te"),
        new("Marathi", "马拉地语", "mr"),
        new("Tamil", "泰米尔语", "ta"),
        new("Ukrainian", "乌克兰语", "uk"),
        new("Tibetan", "藏语", "bo"),
        new("Traditional Mongolian", "传统蒙古语", "mn"),
        new("Cantonese", "粤语", "yue"),
        new("Arabic Kazakh", "阿拉伯字母哈萨克语", "kk"),
        new("Uyghur", "维吾尔语", "ug"),
        new("Greek", "希腊语", "el"),
        new("Romanian", "罗马尼亚语", "ro"),
        new("Hungarian", "匈牙利语", "hu"),
        new("Bulgarian", "保加利亚语", "bg"),
        new("Serbian", "塞尔维亚语", "sr"),
        new("Croatian", "克罗地亚语", "hr"),
        new("Slovak", "斯洛伐克语", "sk"),
        new("Slovenian", "斯洛文尼亚语", "sl"),
        new("Albanian", "阿尔巴尼亚语", "sq"),
        new("Macedonian", "马其顿语", "mk"),
        new("Belarusian", "白俄罗斯语", "be"),
        new("Lithuanian", "立陶宛语", "lt"),
        new("Latvian", "拉脱维亚语", "lv"),
        new("Estonian", "爱沙尼亚语", "et"),
        new("Finnish", "芬兰语", "fi"),
        new("Swedish", "瑞典语", "sv"),
        new("Danish", "丹麦语", "da"),
        new("Norwegian", "挪威语", "nb"),
        new("Norwegian Nynorsk", "新挪威语", "nn"),
        new("Icelandic", "冰岛语", "is"),
        new("Irish", "爱尔兰语", "ga"),
        new("Scottish Gaelic", "苏格兰盖尔语", "gd"),
        new("Welsh", "威尔士语", "cy"),
        new("Catalan", "加泰罗尼亚语", "ca"),
        new("Galician", "加利西亚语", "gl"),
        new("Basque", "巴斯克语", "eu"),
        new("Afrikaans", "南非荷兰语", "af"),
        new("Luxembourgish", "卢森堡语", "lb"),
        new("Maltese", "马耳他语", "mt"),
        new("Esperanto", "世界语", "eo"),
        new("Yiddish", "意第绪语", "yi"),
        new("Armenian", "亚美尼亚语", "hy"),
        new("Georgian", "格鲁吉亚语", "ka"),
        new("Azerbaijani", "阿塞拜疆语", "az"),
        new("Uzbek", "乌兹别克语", "uz"),
        new("Kyrgyz", "吉尔吉斯语", "ky"),
        new("Turkmen", "土库曼语", "tk"),
        new("Tajik", "塔吉克语", "tg"),
        new("Tatar", "鞑靼语", "tt"),
        new("Bashkir", "巴什基尔语", "ba"),
        new("Kurdish", "库尔德语", "ku"),
        new("Central Kurdish", "中库尔德语", "ckb"),
        new("Pashto", "普什图语", "ps"),
        new("Nepali", "尼泊尔语", "ne"),
        new("Sinhala", "僧伽罗语", "si"),
        new("Punjabi", "旁遮普语", "pa"),
        new("Sindhi", "信德语", "sd"),
        new("Assamese", "阿萨姆语", "as"),
        new("Odia", "奥里亚语", "or"),
        new("Kannada", "卡纳达语", "kn"),
        new("Malayalam", "马拉雅拉姆语", "ml"),
        new("Sanskrit", "梵语", "sa"),
        new("Lao", "老挝语", "lo"),
        new("Javanese", "爪哇语", "jv"),
        new("Sundanese", "巽他语", "su"),
        new("Cebuano", "宿务语", "ceb"),
        new("Waray", "瓦瑞语", "war"),
        new("Swahili", "斯瓦希里语", "sw"),
        new("Amharic", "阿姆哈拉语", "am"),
        new("Somali", "索马里语", "so"),
        new("Malagasy", "马达加斯加语", "mg"),
        new("Haitian Creole", "海地克里奥尔语", "ht"),
        new("Cyrillic Kazakh", "西里尔哈萨克语", "kk-Cyrl"),
        new("Cyrillic Mongolian", "西里尔蒙古语", "mn-Cyrl"),
    ];

    private static readonly HashSet<string> HyMt2Abbreviations = new(StringComparer.Ordinal)
    {
        "zh", "zh-TR", "en", "ja", "ko", "fr", "de", "es", "pt", "ru",
        "ar", "it", "nl", "pl", "cs", "tr", "th", "vi", "ms", "id",
        "tl", "hi", "bn", "ur", "fa", "he", "km", "my", "gu", "te",
        "mr", "ta", "uk", "bo", "mn", "yue", "kk", "ug",
    };

    // Hy-MT2's own model card names two languages differently from Hy-MT3's
    // table (Kazakh / Mongolian instead of Arabic Kazakh / Traditional
    // Mongolian) and uses zh-Hant for Traditional Chinese. The prompt has to
    // carry the full name from the card the selected model was trained on.
    private static readonly TranslationLanguage HyMt2TraditionalChinese =
        new("Traditional Chinese", "繁体中文", "zh-Hant");

    private static readonly TranslationLanguage HyMt2Kazakh =
        new("Kazakh", "哈萨克语", "kk");

    private static readonly TranslationLanguage HyMt2Mongolian =
        new("Mongolian", "蒙古语", "mn");

    /// <summary>
    /// The 38 languages Hy-MT2 supports, using Hy-MT2's own names and codes.
    /// Declared after <see cref="All"/> and the override entries so the static
    /// initializers run in order.
    /// </summary>
    public static IReadOnlyList<TranslationLanguage> HyMt2Languages { get; } = All
        .Where(language => HyMt2Abbreviations.Contains(language.Abbreviation))
        .Select(language => language.Abbreviation switch
        {
            "zh-TR" => HyMt2TraditionalChinese,
            "kk" => HyMt2Kazakh,
            "mn" => HyMt2Mongolian,
            _ => language,
        })
        .ToList();

    public static bool IsHyMt2(FlmModel? model)
    {
        if (model is null)
        {
            return false;
        }

        // Real catalog entries report details.family = "hunyuan" for both
        // generations, so the tag is the only reliable discriminator.
        if (HasGenerationToken(model.Tag, "mt3"))
        {
            return false;
        }

        if (HasGenerationToken(model.Tag, "mt2"))
        {
            return true;
        }

        // Compatibility for entries whose tag omits the generation.
        return model.Family.Contains("hy-mt2", StringComparison.OrdinalIgnoreCase)
            || HasGenerationToken(model.Family, "mt2");
    }

    public static IReadOnlyList<TranslationLanguage> For(FlmModel? model) =>
        IsHyMt2(model) ? HyMt2Languages : All;

    public static IReadOnlyList<TranslationLanguage> Search(FlmModel? model, string? query)
    {
        var languages = For(model);
        var needle = query?.Trim() ?? string.Empty;
        if (needle.Length == 0)
        {
            return languages;
        }

        return languages.Where(language => Matches(language, needle))
            .ToList();
    }

    private static bool Matches(TranslationLanguage language, string needle)
    {
        if (language.ChineseName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            language.EnglishName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            language.Abbreviation.Contains(needle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Hy-MT2's card spells Traditional Chinese as zh-Hant while Hy-MT3
        // uses zh-TR; accept either code so the picker finds it whichever
        // spelling the user knows from the model card.
        if (language.Abbreviation is "zh-TR" or "zh-Hant")
        {
            var alias = language.Abbreviation == "zh-TR" ? "zh-Hant" : "zh-TR";
            return alias.Contains(needle, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="generation"/> (e.g. <c>mt2</c>) appears as a
    /// standalone token, so <c>hy-mt2-flash:1.8b</c> matches but a longer word
    /// such as <c>mt20</c> does not.
    /// </summary>
    private static bool HasGenerationToken(string text, string generation)
    {
        var index = text.IndexOf(generation, StringComparison.OrdinalIgnoreCase);
        while (index >= 0)
        {
            var before = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var afterIndex = index + generation.Length;
            var after = afterIndex >= text.Length || !char.IsLetterOrDigit(text[afterIndex]);
            if (before && after)
            {
                return true;
            }

            index = text.IndexOf(generation, index + 1, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// The model-card instruction. Hy-MT2 documents its own wording, not the
    /// Hy-MT3 sentence, so the two families must not share a prompt.
    /// </summary>
    public static string BuildSystemPrompt(FlmModel? model, TranslationLanguage target) =>
        IsHyMt2(model)
            ? $"Translate the following segment into {target.EnglishName}, " +
              "without additional explanation."
            : $"Translate the following text into {target.EnglishName}. " +
              "Note that you should only output the translated result without any additional explanation.";
}
