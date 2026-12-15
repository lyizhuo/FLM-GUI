using System.Net;
using System.Security.Cryptography;
using System.Text;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Update;

namespace FlmConsole.Tests.Update;

public class UpdateServiceTests
{
    private const string ReleasesJson = """
        {
          "tag_name": "v1.0.15",
          "body": "release notes",
          "published_at": "2025-01-02T03:04:05Z",
          "assets": [
            {
              "name": "flm-setup.msi",
              "browser_download_url": "https://example.invalid/flm-setup.msi",
              "size": 3,
              "digest": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
            }
          ]
        }
        """;

    private static FakeFlmCli InstalledCli(string version = "1.0.14") => new()
    {
        RunHandler = (_, _, _) => Task.FromResult(
            new FlmProcessResult(0, $$"""{"version":"{{version}}"}""", string.Empty)),
    };

    // ------------------------------------------------------------ CheckAsync

    [Fact]
    public async Task CheckAsync_CliTimeout_ReturnsErrorInsteadOfThrowing()
    {
        var cli = new FakeFlmCli
        {
            RunHandler = (_, _, _) => Task.FromException<FlmProcessResult>(new TimeoutException("flm 命令超时")),
        };
        var service = new UpdateService(cli, new HttpClient(new RejectHandler()), NullLogger<UpdateService>.Instance);

        var result = await service.CheckAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(result.InstalledVersion);
        Assert.False(result.UpdateAvailable);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task CheckAsync_CliThrowsUnexpected_ReturnsErrorInsteadOfThrowing()
    {
        var cli = new FakeFlmCli
        {
            RunHandler = (_, _, _) => Task.FromException<FlmProcessResult>(new IOException("boom")),
        };
        var service = new UpdateService(cli, new HttpClient(new RejectHandler()), NullLogger<UpdateService>.Instance);

        var result = await service.CheckAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(result.InstalledVersion);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task CheckAsync_CallerCancellation_ThrowsOce()
    {
        var cli = new FakeFlmCli
        {
            RunHandler = (_, _, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new FlmProcessResult(0, "{\"version\":\"1.0.14\"}", string.Empty));
            },
        };
        var service = new UpdateService(cli, new HttpClient(new RejectHandler()), NullLogger<UpdateService>.Instance);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckAsync(cts.Token));
    }

    [Fact]
    public async Task CheckAsync_Success_ParsesVersionInstallerAndDigest()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ReleasesJson, Encoding.UTF8, "application/json"),
        }));
        var service = new UpdateService(InstalledCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance);

        var result = await service.CheckAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(result.Error);
        Assert.Equal("1.0.14", result.InstalledVersion);
        Assert.True(result.UpdateAvailable);
        Assert.NotNull(result.Latest);
        Assert.Equal("1.0.15", result.Latest!.Version);
        Assert.Equal("https://example.invalid/flm-setup.msi", result.Latest.WindowsInstallerUrl);
        Assert.Equal(3L, result.Latest.WindowsInstallerBytes ?? -1L);
        Assert.Equal("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            result.Latest.WindowsInstallerDigest);
        Assert.Equal("release notes", result.Latest.Notes);
    }

    [Fact]
    public async Task CheckAsync_GitHubTimeout_ReturnsError()
    {
        var handler = new StubHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new TaskCanceledException("timeout")));
        var service = new UpdateService(InstalledCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance);

        var result = await service.CheckAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("1.0.14", result.InstalledVersion);
        Assert.NotNull(result.Error);
        Assert.Contains("超时", result.Error);
    }

    [Fact]
    public async Task CheckAsync_GitHubHttpError_ReturnsError()
    {
        var handler = new StubHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")));
        var service = new UpdateService(InstalledCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance);

        var result = await service.CheckAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(result.Error);
        Assert.False(result.UpdateAvailable);
    }

    [Fact]
    public async Task GetInstalledVersionAsync_ToleratesLogLinesAroundJson()
    {
        var cli = new FakeFlmCli
        {
            RunHandler = (_, _, _) => Task.FromResult(new FlmProcessResult(
                0,
                "[FLM] Warning: {\"x\":1} ignored\n{\"version\":\"1.0.14\"}\n[FLM] done",
                string.Empty)),
        };
        var service = new UpdateService(cli, new HttpClient(new RejectHandler()), NullLogger<UpdateService>.Instance);

        Assert.Equal("1.0.14", await service.GetInstalledVersionAsync());
    }

    [Fact]
    public async Task GetInstalledVersionAsync_Timeout_ReturnsNull()
    {
        var cli = new FakeFlmCli
        {
            RunHandler = (_, _, _) => Task.FromException<FlmProcessResult>(new TimeoutException("flm 命令超时")),
        };
        var service = new UpdateService(cli, new HttpClient(new RejectHandler()), NullLogger<UpdateService>.Instance);

        Assert.Null(await service.GetInstalledVersionAsync());
    }

    // ------------------------------------------------------------ InstallAsync

    [Fact]
    public async Task InstallAsync_UsesRandomDirectoryFixedFileNameAndCleansUp()
    {
        var bytes = new byte[] { 0x4D, 0x53, 0x49 };
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes),
        }));
        var launcher = new RecordingLauncher(0);
        var service = new UpdateService(new FakeFlmCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, launcher);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "../../evil",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
        });

        Assert.True(result.Success, result.Message);
        var msiPath = Assert.Single(launcher.Paths);
        Assert.Equal("flm-setup.msi", Path.GetFileName(msiPath));

        var directory = Path.GetDirectoryName(msiPath)!;
        var tempRoot = Path.Combine(Path.GetTempPath(), "FlmConsole-update");
        Assert.Equal(tempRoot, Path.GetDirectoryName(directory));
        Assert.Equal(32, Path.GetFileName(directory).Length); // Guid "N"
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task InstallAsync_MatchingDigest_RunsInstaller()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes));
        var handler = new ByteResponseHandler(bytes);
        var launcher = new RecordingLauncher(0);
        var service = new UpdateService(new FakeFlmCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, launcher);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
            WindowsInstallerDigest = digest,
        });

        Assert.True(result.Success, result.Message);
        Assert.Single(launcher.Paths);
    }

    [Fact]
    public async Task InstallAsync_DigestMismatch_RefusesToRunInstaller()
    {
        var handler = new ByteResponseHandler([1, 2, 3, 4]);
        var launcher = new RecordingLauncher(0);
        var service = new UpdateService(new FakeFlmCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, launcher);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
            WindowsInstallerDigest = "sha256:" + new string('0', 64),
        });

        Assert.False(result.Success);
        Assert.Contains("校验", result.Message);
        Assert.Empty(launcher.Paths);
    }

    [Fact]
    public async Task InstallAsync_UnsupportedDigestFormat_FailsClosed()
    {
        var handler = new ByteResponseHandler([1, 2, 3, 4]);
        var launcher = new RecordingLauncher(0);
        var service = new UpdateService(new FakeFlmCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, launcher);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
            WindowsInstallerDigest = "sha512:abcd",
        });

        Assert.False(result.Success);
        Assert.Contains("摘要", result.Message);
        Assert.Empty(launcher.Paths);
    }

    [Fact]
    public async Task InstallAsync_UserCancellation_ThrowsOceAndDoesNotRunInstaller()
    {
        var handler = new HangingHandler();
        var launcher = new RecordingLauncher(0);
        var service = new UpdateService(new FakeFlmCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, launcher);
        using var cts = new CancellationTokenSource();

        var task = service.InstallAsync(
            new FlmRelease
            {
                Version = "1.0.15",
                WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
            },
            cancellationToken: cts.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(launcher.Paths);
    }

    [Fact]
    public async Task InstallAsync_HttpError_ReturnsFailureResult()
    {
        var handler = new StubHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("offline")));
        var launcher = new RecordingLauncher(0);
        var service = new UpdateService(new FakeFlmCli(), new HttpClient(handler), NullLogger<UpdateService>.Instance, launcher);

        var result = await service.InstallAsync(new FlmRelease
        {
            Version = "1.0.15",
            WindowsInstallerUrl = "https://example.invalid/flm-setup.msi",
        });

        Assert.False(result.Success);
        Assert.Empty(launcher.Paths);
    }

    // ------------------------------------------------------------ helpers

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class RejectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new InvalidOperationException("HTTP should not be called"));
    }

    private sealed class ByteResponseHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class RecordingLauncher(int exitCode) : IInstallerLauncher
    {
        public List<string> Paths { get; } = [];

        public Task<int> RunAsync(string msiPath, CancellationToken cancellationToken = default)
        {
            Paths.Add(msiPath);
            return Task.FromResult(exitCode);
        }
    }
}
