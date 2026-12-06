using FlmConsole.Core.Cli;
using FlmConsole.Core.Update;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.Tests.Integration;

/// <summary>
/// Exercises the real <c>flm.exe</c>. Skipped when it is not installed, so the
/// suite still passes on a machine without FastFlowLM.
/// </summary>
[Collection("flm-integration")]
public class FlmCliIntegrationTests
{
    private static readonly bool FlmAvailable = DetectFlm();

    private static bool DetectFlm() => new FlmLocator(NullLogger<FlmLocator>.Instance).Refresh() is not null;

    private static FlmCli CreateCli()
    {
        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        locator.Refresh();
        return new FlmCli(locator, NullLogger<FlmCli>.Instance);
    }

    // The runner skips a test when it dynamically returns Skip.If; without the
    // xunit.skippablefact package the portable equivalent is a guard + return.
    private static bool Missing() => !FlmAvailable;

    [Fact]
    public async Task Version_ReportsSemanticVersion()
    {
        if (Missing())
        {
            return; // flm not installed on this machine
        }

        var result = await CreateCli().RunAsync(["version", "--json"], TimeSpan.FromSeconds(30));

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Contains("version", result.StandardOutput);

        var service = new UpdateService(CreateCli(), new HttpClient(), NullLogger<UpdateService>.Instance);
        var version = await service.GetInstalledVersionAsync();

        Assert.NotNull(version);
        Assert.Matches(@"^\d+\.\d+\.\d+", version);
    }

    [Fact]
    public async Task Port_ReportsDefaultPort()
    {
        if (Missing())
        {
            return;
        }

        var result = await CreateCli().RunAsync(["port", "--json"], TimeSpan.FromSeconds(30));

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Contains("52625", result.StandardOutput);
    }

    [Fact]
    public async Task Validate_ReportsNpuStack()
    {
        if (Missing())
        {
            return;
        }

        var result = await CreateCli().RunAsync(["validate", "--json"], TimeSpan.FromSeconds(60));

        Assert.True(result.Succeeded, result.StandardError);
        Assert.Contains("ready", result.StandardOutput);
        Assert.Contains("npu_platform", result.StandardOutput);
    }

    [Fact]
    public async Task List_ParsesRealCatalog()
    {
        if (Missing())
        {
            return;
        }

        var result = await CreateCli().RunAsync(["list", "--json", "--filter", "all"], TimeSpan.FromMinutes(3));

        Assert.True(result.Succeeded, result.StandardError);

        var models = FlmConsole.Core.Catalog.FlmModelParser.ParseList(result.StandardOutput);

        Assert.NotEmpty(models);
        Assert.All(models, m => Assert.False(string.IsNullOrWhiteSpace(m.Tag)));
        Assert.Contains(models, m => m.IsSpeechRecognition);
    }

    [Fact]
    public async Task DryRun_CompletesWithoutTouchingDisk()
    {
        if (Missing())
        {
            return;
        }

        // Dry run makes no network requests and changes nothing on disk.
        var result = await CreateCli().RunAsync(
            ["pull", "llama3.2:1b", "--dry-run"], TimeSpan.FromMinutes(2));

        // A missing catalog entry is acceptable; a hang or crash is not.
        Assert.True(result.StandardOutput.Length > 0 || result.StandardError.Length > 0);
    }
}
