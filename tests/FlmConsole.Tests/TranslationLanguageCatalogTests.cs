using FlmConsole.Core.Catalog;
using FlmConsole.Core.Models;
using FlmConsole.Core.Translation;
using Xunit;

namespace FlmConsole.Tests;

public class TranslationLanguageCatalogTests
{
    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "flm-list-real.json");

    [Fact]
    public void HyMt3_ExposesAll102Languages()
    {
        var model = Model("hy-mt3-flash:1.8b");

        Assert.Equal(102, TranslationLanguageCatalog.For(model).Count);
        Assert.Equal(102, TranslationLanguageCatalog.All.Count);
    }

    [Fact]
    public void All_HasUniqueAbbreviationsAndEnglishNames()
    {
        Assert.Equal(
            102,
            TranslationLanguageCatalog.All.Select(language => language.Abbreviation)
                .Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            102,
            TranslationLanguageCatalog.All.Select(language => language.EnglishName)
                .Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void HyMt2_ExposesExactlyIts38Languages()
    {
        var model = Model("hy-mt2-flash:1.8b");

        var languages = TranslationLanguageCatalog.For(model);

        // Membership matters, not just the count: the 38-language subset is
        // fixed by the model card and its codes differ from Hy-MT3 for
        // Traditional Chinese.
        Assert.Equal(
            new[]
            {
                "zh", "zh-Hant", "en", "ja", "ko", "fr", "de", "es", "pt", "ru",
                "ar", "it", "nl", "pl", "cs", "tr", "th", "vi", "ms", "id",
                "tl", "hi", "bn", "ur", "fa", "he", "km", "my", "gu", "te",
                "mr", "ta", "uk", "bo", "mn", "yue", "kk", "ug",
            },
            languages.Select(language => language.Abbreviation));
        Assert.DoesNotContain(languages, language => language.Abbreviation == "el");
    }

    [Fact]
    public void HyMt2_NamesComeFromItsOwnCard()
    {
        var hyMt2 = Model("hy-mt2-flash:1.8b");
        var hyMt3 = Model("hy-mt3-flash:1.8b");

        var hyMt2Languages = TranslationLanguageCatalog.For(hyMt2);
        var hyMt3Languages = TranslationLanguageCatalog.For(hyMt3);

        var traditional = hyMt2Languages.Single(language => language.EnglishName == "Traditional Chinese");
        Assert.Equal("zh-Hant", traditional.Abbreviation);
        Assert.Equal("繁体中文", traditional.ChineseName);
        Assert.Equal(
            "zh-TR",
            hyMt3Languages.Single(language => language.EnglishName == "Traditional Chinese").Abbreviation);

        var kazakh = hyMt2Languages.Single(language => language.Abbreviation == "kk");
        Assert.Equal("Kazakh", kazakh.EnglishName);
        Assert.Equal("哈萨克语", kazakh.ChineseName);

        var mongolian = hyMt2Languages.Single(language => language.Abbreviation == "mn");
        Assert.Equal("Mongolian", mongolian.EnglishName);
        Assert.Equal("蒙古语", mongolian.ChineseName);

        // Hy-MT3 keeps the long names from its own table.
        Assert.Equal(
            "Arabic Kazakh",
            hyMt3Languages.Single(language => language.Abbreviation == "kk").EnglishName);
        Assert.Equal(
            "Traditional Mongolian",
            hyMt3Languages.Single(language => language.Abbreviation == "mn").EnglishName);
    }

    [Theory]
    [InlineData("hy-mt2-flash:1.8b", "hunyuan", true)]
    [InlineData("hy-mt3-flash:1.8b", "hunyuan", false)]
    [InlineData("hunyuan-mt2:1.8b", "hunyuan", true)]
    [InlineData("hunyuan-mt3:1.8b", "hunyuan", false)]
    [InlineData("hy-mt2.5-flash:1.8b", "hunyuan", true)]
    [InlineData("translate:1.8b", "hy-mt2", true)]
    [InlineData("translate:1.8b", "hunyuan", false)]
    [InlineData("mt20:1b", "hunyuan", false)]
    [InlineData("some-mt3-flash:1b", "hunyuan", false)]
    public void IsHyMt2_UsesTheGenerationTokenInTheTag(string tag, string family, bool expected)
    {
        Assert.Equal(expected, TranslationLanguageCatalog.IsHyMt2(Model(tag, family)));
    }

    [Fact]
    public void IsHyMt2_NullModelIsNotHyMt2()
    {
        Assert.False(TranslationLanguageCatalog.IsHyMt2(null));
    }

    [Fact]
    public void RealCatalogFixture_ClassifiesHyMt2AndHyMt3()
    {
        var models = FlmModelParser.ParseList(File.ReadAllText(FixturePath));
        var hyMt2 = models.Single(model => model.Tag == "hy-mt2-flash:1.8b");
        var hyMt3 = models.Single(model => model.Tag == "hy-mt3-flash:1.8b");

        // The real catalog reports details.family = "hunyuan" for both
        // generations, so only the tag can tell them apart.
        Assert.Equal("hunyuan", hyMt2.Family);
        Assert.Equal("hunyuan", hyMt3.Family);

        Assert.True(TranslationLanguageCatalog.IsHyMt2(hyMt2));
        Assert.False(TranslationLanguageCatalog.IsHyMt2(hyMt3));
        Assert.Equal(38, TranslationLanguageCatalog.For(hyMt2).Count);
        Assert.Equal(102, TranslationLanguageCatalog.For(hyMt3).Count);

        Assert.Equal(
            "Kazakh",
            TranslationLanguageCatalog.For(hyMt2).Single(language => language.Abbreviation == "kk").EnglishName);
        Assert.Equal(
            "Arabic Kazakh",
            TranslationLanguageCatalog.For(hyMt3).Single(language => language.Abbreviation == "kk").EnglishName);
    }

    [Fact]
    public void SystemPrompt_MatchesEachModelCard()
    {
        var english = TranslationLanguageCatalog.All.Single(language => language.Abbreviation == "en");
        var hyMt3 = Model("hy-mt3-flash:1.8b");
        var hyMt2 = Model("hy-mt2-flash:1.8b");

        Assert.Equal(
            "Translate the following text into English. Note that you should only output " +
            "the translated result without any additional explanation.",
            TranslationLanguageCatalog.BuildSystemPrompt(hyMt3, english));
        Assert.Equal(
            "Translate the following segment into English, without additional explanation.",
            TranslationLanguageCatalog.BuildSystemPrompt(hyMt2, english));
    }

    [Fact]
    public void SystemPrompt_UsesTheLanguageNameOfTheSelectedFamily()
    {
        var hyMt2 = Model("hy-mt2-flash:1.8b");
        var hyMt3 = Model("hy-mt3-flash:1.8b");

        var hyMt2Kazakh = TranslationLanguageCatalog.For(hyMt2)
            .Single(language => language.Abbreviation == "kk");
        var hyMt3Kazakh = TranslationLanguageCatalog.For(hyMt3)
            .Single(language => language.Abbreviation == "kk");

        Assert.Equal(
            "Translate the following segment into Kazakh, without additional explanation.",
            TranslationLanguageCatalog.BuildSystemPrompt(hyMt2, hyMt2Kazakh));
        Assert.Equal(
            "Translate the following text into Arabic Kazakh. Note that you should only output " +
            "the translated result without any additional explanation.",
            TranslationLanguageCatalog.BuildSystemPrompt(hyMt3, hyMt3Kazakh));

        var hyMt2Mongolian = TranslationLanguageCatalog.For(hyMt2)
            .Single(language => language.Abbreviation == "mn");
        Assert.Equal(
            "Translate the following segment into Mongolian, without additional explanation.",
            TranslationLanguageCatalog.BuildSystemPrompt(hyMt2, hyMt2Mongolian));
    }

    [Fact]
    public void Search_MatchesNameCodeAndCase()
    {
        var model = Model("hy-mt3-flash:1.8b");

        Assert.Contains(TranslationLanguageCatalog.Search(model, "日语"),
            language => language.Abbreviation == "ja");
        Assert.Contains(TranslationLanguageCatalog.Search(model, "english"),
            language => language.Abbreviation == "en");
        Assert.Contains(TranslationLanguageCatalog.Search(model, "JAPANESE"),
            language => language.Abbreviation == "ja");
        Assert.Contains(TranslationLanguageCatalog.Search(model, " 日语 "),
            language => language.Abbreviation == "ja");
        Assert.Contains(TranslationLanguageCatalog.Search(model, "zh-TR"),
            language => language.Abbreviation == "zh-TR");
        Assert.Contains(TranslationLanguageCatalog.Search(model, "zh-Hant"),
            language => language.Abbreviation == "zh-TR");
    }

    [Fact]
    public void Search_ScopesToTheModelAndAcceptsTraditionalChineseAliases()
    {
        var hyMt2 = Model("hy-mt2-flash:1.8b");

        Assert.Equal(38, TranslationLanguageCatalog.Search(hyMt2, "   ").Count);
        Assert.Equal(102, TranslationLanguageCatalog.Search(null, string.Empty).Count);
        Assert.Contains(TranslationLanguageCatalog.Search(hyMt2, "zh-Hant"),
            language => language.Abbreviation == "zh-Hant");
        Assert.Contains(TranslationLanguageCatalog.Search(hyMt2, "zh-TR"),
            language => language.Abbreviation == "zh-Hant");
        Assert.Contains(TranslationLanguageCatalog.Search(hyMt2, "Kazakh"),
            language => language.Abbreviation == "kk");

        // Languages Hy-MT3 adds are not offered for a Hy-MT2 model.
        Assert.Empty(TranslationLanguageCatalog.Search(hyMt2, "Greek"));
        Assert.Empty(TranslationLanguageCatalog.Search(hyMt2, "Arabic Kazakh"));
    }

    private static FlmModel Model(string tag, string family = "hunyuan") => new()
    {
        Tag = tag,
        Family = family,
        Kind = FlmModelKind.Llm,
        IsInstalled = true,
        Labels = ["translation", "single-turn"],
    };
}
