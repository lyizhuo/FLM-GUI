using FlmConsole.Core.Models;

namespace FlmConsole.Tests.Models;

public class FlmModelTests
{
    [Theory]
    [InlineData(0L, "—")]
    [InlineData(-1L, "—")]
    [InlineData(500_000_000L, "500 MB")]
    [InlineData(999_400_000L, "999 MB")]
    [InlineData(999_499_999L, "999 MB")]
    [InlineData(999_500_000L, "1.0 GB")]
    [InlineData(999_999_999L, "1.0 GB")]
    [InlineData(1_000_000_000L, "1.0 GB")]
    [InlineData(1_800_000_000L, "1.8 GB")]
    public void SizeDisplay_NeverRoundsUpToThousandMegabytes(long bytes, string expected)
    {
        Assert.Equal(expected, (Model() with { SizeBytes = bytes }).SizeDisplay);
    }

    [Theory]
    [InlineData(0, "—")]
    [InlineData(-1024, "—")]
    [InlineData(1024, "1K")]
    [InlineData(4096, "4K")]
    [InlineData(8192, "8K")]
    [InlineData(32768, "32K")]
    [InlineData(1500, "1.5K")]
    [InlineData(1_048_576, "1M")]
    [InlineData(2_097_152, "2M")]
    [InlineData(1_500_000, "1.5M")]
    public void ContextDisplay_SwitchesToMillionsInsteadOfPrinting1024K(int context, string expected)
    {
        Assert.Equal(expected, (Model() with { ContextLength = context }).ContextDisplay);
    }

    [Fact]
    public void Labels_DriveTranslationAndSingleTurnFlags()
    {
        var model = Model() with { Labels = ["translation", "Single-Turn"] };

        Assert.True(model.IsTranslation);
        Assert.True(model.IsSingleTurn);
        Assert.True(model.HasLabel("single-turn"));
        Assert.False(model.HasLabel("vision"));
        Assert.False(Model().IsTranslation);
        Assert.False(Model().IsSingleTurn);
    }

    [Fact]
    public void Equality_ComparesListPropertiesByValue()
    {
        var first = Model() with
        {
            Labels = ["translation", "single-turn"],
            Files = ["config.json", "model.q4nx"],
            IsInstalled = true,
        };
        var second = Model() with
        {
            Labels = ["translation", "single-turn"],
            Files = ["config.json", "model.q4nx"],
            IsInstalled = true,
        };

        Assert.NotSame(first.Labels, second.Labels);
        Assert.NotSame(first.Files, second.Files);
        Assert.Equal(first, second);
        Assert.True(first == second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void Equality_DiffersWhenAnyFieldOrListElementDiffers()
    {
        var baseline = Model() with
        {
            Labels = ["translation", "single-turn"],
            Files = ["config.json"],
            IsInstalled = true,
        };

        Assert.NotEqual(baseline, baseline with { Tag = "other:1b" });
        Assert.NotEqual(baseline, baseline with { Name = "Other" });
        Assert.NotEqual(baseline, baseline with { Kind = FlmModelKind.Asr });
        Assert.NotEqual(baseline, baseline with { Lab = "OtherLab" });
        Assert.NotEqual(baseline, baseline with { Labels = ["translation"] });
        Assert.NotEqual(baseline, baseline with { Labels = ["single-turn", "translation"] });
        Assert.NotEqual(baseline, baseline with { Files = ["other.json"] });
        Assert.NotEqual(baseline, baseline with { IsInstalled = false });
        Assert.NotEqual(baseline, baseline with { FootprintGb = 1.4 });
        Assert.NotEqual(baseline, baseline with { BaseModel = "base:1b" });
    }

    [Fact]
    public void FlmModelKind_HasStableNumericValues()
    {
        Assert.Equal(0, (int)FlmModelKind.Llm);
        Assert.Equal(1, (int)FlmModelKind.Vlm);
        Assert.Equal(2, (int)FlmModelKind.Asr);
        Assert.Equal(3, (int)FlmModelKind.Embedding);
        Assert.Equal(4, (int)FlmModelKind.Decision);
    }

    private static FlmModel Model() => new()
    {
        Tag = "qwen3:0.6b",
        Name = "Qwen3-0.6B",
        Family = "qwen3",
        Lab = "Alibaba",
    };
}
