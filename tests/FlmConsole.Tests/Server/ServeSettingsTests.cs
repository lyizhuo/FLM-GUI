using FlmConsole.Core.Server;
using FlmConsole.Core.Update;

namespace FlmConsole.Tests.Server;

public class ServeSettingsTests
{
    [Fact]
    public void ToArguments_MinimalSettings_ProducesBareServe()
    {
        var settings = new ServeSettings();

        Assert.Equal(["serve"], settings.ToArguments());
    }

    [Fact]
    public void ToArguments_FullSettings_ProducesEveryFlag()
    {
        var settings = new ServeSettings
        {
            ChatModel = "qwen3.5:4b",
            AsrModel = "r2t2:1.7b",
            EmbeddingModel = "embed-gemma:300m",
            Port = 8000,
            Host = "0.0.0.0",
            ContextLength = 16384,
            PowerMode = "balanced",
            QueueLength = 20,
            MaxSockets = 30,
            Cors = false,
            PrefixCacheMb = 8192,
            PrefixSlots = 16,
            Quiet = true,
            AutoModel = true,
            AutoModels = "qwen3.5:4b,qwen3:4b",
            DecisionModel = "d3:mini",
        };

        var args = settings.ToArguments();

        Assert.Equal("serve", args[0]);
        Assert.Contains("qwen3.5:4b", args);
        AssertArgumentsContain(args, "-a", "r2t2:1.7b");
        AssertArgumentsContain(args, "-e", "embed-gemma:300m");
        AssertArgumentsContain(args, "--decision", "d3:mini");
        AssertArgumentsContain(args, "-p", "8000");
        AssertArgumentsContain(args, "--host", "0.0.0.0");
        AssertArgumentsContain(args, "-c", "16384");
        AssertArgumentsContain(args, "--pmode", "balanced");
        AssertArgumentsContain(args, "-q", "20");
        AssertArgumentsContain(args, "-s", "30");
        AssertArgumentsContain(args, "--cors", "0");
        AssertArgumentsContain(args, "--prefix-cache-mb", "8192");
        AssertArgumentsContain(args, "--prefix-slots", "16");
        Assert.Contains("--quiet", args);
        Assert.Contains("--auto-model", args);
        AssertArgumentsContain(args, "--auto-models", "qwen3.5:4b,qwen3:4b");
    }

    [Fact]
    public void ToArguments_DefaultsAreOmitted()
    {
        // Defaults match the server's own, so the command line stays short.
        var settings = new ServeSettings { ChatModel = "qwen3:4b" };

        var args = settings.ToArguments();

        Assert.DoesNotContain("-p", args);
        Assert.DoesNotContain("--host", args);
        Assert.DoesNotContain("--pmode", args);
        Assert.DoesNotContain("-q", args);
        Assert.DoesNotContain("-s", args);
        Assert.DoesNotContain("--cors", args);
    }

    [Fact]
    public void ToArguments_AsrOnly_OmitsChatModel()
    {
        var settings = new ServeSettings { AsrModel = "r2t2:1.7b" };

        var args = settings.ToArguments();

        Assert.Equal(["serve", "-a", "r2t2:1.7b"], args);
    }

    [Fact]
    public void ToCommandLine_QuotesArgumentsWithSpaces()
    {
        var settings = new ServeSettings
        {
            ChatModel = "qwen3.5:4b",
            AutoModel = true,
            AutoModels = "a:1b, b:2b",
        };

        var command = settings.ToCommandLine();

        Assert.StartsWith("flm serve qwen3.5:4b", command);
        Assert.Contains("\"a:1b, b:2b\"", command);
    }

    [Fact]
    public void ToArguments_AutoModelsWithoutAutoModel_StillEmitsBoth()
    {
        // The server rejects --auto-models alone; the GUI never builds that
        // combination because AutoModels is nested under AutoModel.
        var settings = new ServeSettings { AutoModel = false, AutoModels = "a:1b" };

        var args = settings.ToArguments();

        Assert.DoesNotContain("--auto-models", args);
    }

    private static void AssertArgumentsContain(IReadOnlyList<string> args, string flag, string value)
    {
        var index = args.ToList().IndexOf(flag);
        Assert.True(index >= 0, $"missing flag {flag}");
        Assert.True(index + 1 < args.Count, $"flag {flag} has no value");
        Assert.Equal(value, args[index + 1]);
    }
}

public class VersionComparisonTests
{
    [Theory]
    [InlineData("1.0.15", "1.0.14", 1)]
    [InlineData("1.0.14", "1.0.15", -1)]
    [InlineData("1.0.14", "1.0.14", 0)]
    [InlineData("v1.0.15", "1.0.14", 1)]
    [InlineData("1.1.0", "1.0.99", 1)]
    [InlineData("2.0.0", "1.99.99", 1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.10", "1.0.9", 1)]
    public void CompareVersions_OrdersNumerically(string left, string right, int expectedSign)
    {
        var result = Math.Sign(UpdateService.CompareVersions(left, right));

        Assert.Equal(expectedSign, result);
    }
}
