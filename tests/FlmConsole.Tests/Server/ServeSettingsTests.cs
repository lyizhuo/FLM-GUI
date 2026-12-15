using FlmConsole.Core.Server;
using FlmConsole.Core.Cli;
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
    public void ToArguments_AutoModelsWithoutAutoModel_IsDropped()
    {
        // The server rejects --auto-models alone; the GUI never builds that
        // combination because AutoModels is nested under AutoModel.
        var settings = new ServeSettings { AutoModel = false, AutoModels = "a:1b" };

        var args = settings.ToArguments();

        Assert.DoesNotContain("--auto-models", args);
    }

    [Theory]
    [InlineData("*", "127.0.0.1")]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("::", "::1")]
    [InlineData("[::]", "::1")]
    [InlineData("::1", "::1")]
    [InlineData("[::1]", "::1")]
    [InlineData("localhost", "localhost")]
    public void ToServerOptions_MapsWildcardBindHostsToConnectableAddress(string host, string expected)
    {
        var settings = new ServeSettings { Host = host, Port = 52626 };

        var options = settings.ToServerOptions();

        Assert.Equal(expected, options.Host);
        Assert.Equal(52626, options.Port);
        Assert.EndsWith(":52626/", options.BaseUri.AbsoluteUri);
    }

    [Fact]
    public void ToServerOptions_KeepsRawBindHostForCliArguments()
    {
        var settings = new ServeSettings { Host = "*" };

        AssertArgumentsContain(settings.ToArguments(), "--host", "*");
        Assert.Equal("127.0.0.1", settings.ToServerOptions().Host);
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

public class UpdateInstallTests
{
    [Fact]
    public void ElevatedInstaller_UsesRunAsForThePerMachineMsi()
    {
        // The FLM MSI is per-machine. Without the runas verb msiexec runs at
        // medium integrity and silently fails with 1603/1730. Use the full
        // System32 path so a planted msiexec.exe cannot be resolved via PATH.
        var psi = MsiInstallerLauncher.CreateStartInfo(@"C:\Temp\flm-1.0.15.msi");

        Assert.True(psi.UseShellExecute);
        Assert.Equal("runas", psi.Verb);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), psi.FileName);
        Assert.Equal(["/i", @"C:\Temp\flm-1.0.15.msi", "/qn", "/norestart"], psi.ArgumentList);
    }

    [Fact]
    public async Task InstallAsync_NeverReportsSuccessWhenTheInstallerIsCancelled()
    {
        using var handler = new StubMsiHandler();
        var fake = new FakeLauncher(new System.ComponentModel.Win32Exception(1223));
        var service = new UpdateService(
            new NoCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, fake);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
        });

        Assert.False(result.Success);
        Assert.Contains("取消", result.Message);
        Assert.True(fake.Called);
    }

    [Fact]
    public async Task InstallAsync_MapsInstaller1603ToAnActionableMessage()
    {
        using var handler = new StubMsiHandler();
        var fake = new FakeLauncher(1603);
        var service = new UpdateService(
            new NoCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, fake);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
        });

        Assert.False(result.Success);
        Assert.Contains("管理员", result.Message);
        Assert.DoesNotContain("1603", result.Message);
        Assert.True(fake.Called);
    }

    [Fact]
    public async Task InstallAsync_ReportsDownloadAndIndeterminateInstallPhases()
    {
        using var handler = new StubMsiHandler();
        var fake = new FakeLauncher(0);
        var service = new UpdateService(
            new NoCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, fake);
        var stages = new List<UpdateInstallStage>();
        var progress = new SynchronousProgress<UpdateInstallProgress>(
            update => stages.Add(update.Stage));

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
            WindowsInstallerBytes = 3,
        }, progress);

        Assert.True(result.Success);
        Assert.Equal(
            [UpdateInstallStage.Preparing, UpdateInstallStage.Downloading,
             UpdateInstallStage.Installing],
            stages.Distinct());
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class FakeLauncher : IInstallerLauncher
    {
        private readonly int? _exitCode;
        private readonly Exception? _error;

        public FakeLauncher(int exitCode) => _exitCode = exitCode;

        public FakeLauncher(Exception error) => _error = error;

        public bool Called { get; private set; }

        public Task<int> RunAsync(string msiPath, CancellationToken cancellationToken = default)
        {
            Called = true;
            return _error is null ? Task.FromResult(_exitCode!.Value) : Task.FromException<int>(_error);
        }
    }

    private sealed class StubMsiHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0x4D, 0x53, 0x49]),
            });
    }

    private sealed class NoCli : IFlmCli
    {
        public Task<FlmProcessResult> RunAsync(
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new FlmProcessResult(1, string.Empty, "not installed"));

        public IFlmProcess Start(
            IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string>? environment = null) =>
            throw new InvalidOperationException();
    }
}
