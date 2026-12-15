using System.IO;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// Storage page behaviour without a window: path changes refresh everything
/// derived from the path, verify-all is guarded and never throws out, and a
/// missing/failing CLI degrades instead of failing page activation.
/// </summary>
public class StorageViewModelTests
{
    [Fact]
    public async Task SetModelPath_RefreshesPackagesWarningAndDiskUsage()
    {
        var root = Path.Combine(Path.GetTempPath(), "flm-storage-" + Guid.NewGuid().ToString("N"));
        var defaultPath = Path.Combine(root, ".flm");
        var path = new FakePath(defaultPath);
        var cli = new FakeCli();
        var catalog = new FakeCatalog([InstalledModel("qwen3:0.6b")]);
        var validation = new FakeValidation { Report = Validation() };
        var notifications = new RecordingNotifications();
        var vm = Create(path, cli, catalog, validation, notifications);

        await vm.ActivateAsync();
        Assert.Equal(defaultPath, vm.CurrentPath);
        Assert.Equal(Path.Combine(defaultPath, "models"), vm.PackagesPath);
        Assert.Equal(string.Empty, vm.PathWarning);
        Assert.Single(vm.DiskUsage);
        Assert.True(vm.VerifyAllCommand.CanExecute(null));

        var modelsPath = Path.Combine(root, ".flm", "models");
        await vm.SetModelPathAsync(modelsPath);

        Assert.Equal(1, path.SetCalls);
        Assert.Equal(modelsPath, vm.CurrentPath);
        Assert.Equal(Path.Combine(modelsPath, "models"), vm.PackagesPath);
        Assert.Contains(defaultPath, vm.PathWarning);
        Assert.Contains("models", vm.PathWarning);
        Assert.Equal(string.Empty, vm.PathHint);
        Assert.Equal(1, catalog.ForceReloadCount);
        Assert.True(vm.VerifyAllCommand.CanExecute(null));
        Assert.Contains(notifications.Messages, m => m.Kind == "success" && m.Title == "模型路径已更新");
    }

    [Fact]
    public async Task SetModelPath_Error_NotifiesAndKeepsCurrentPath()
    {
        var path = new FakePath(Path.Combine(Path.GetTempPath(), "flm-storage-default"));
        var catalog = new FakeCatalog([]);
        var notifications = new RecordingNotifications();
        var vm = Create(path, new FakeCli(), catalog, new FakeValidation(), notifications);
        await vm.ActivateAsync();
        path.SetException = new InvalidOperationException("cannot write registry");

        await vm.SetModelPathAsync(Path.Combine(Path.GetTempPath(), "elsewhere"));

        var error = Assert.Single(notifications.Messages, m => m.Kind == "error");
        Assert.Equal("无法设置路径", error.Title);
        Assert.Equal("cannot write registry", error.Detail);
        Assert.Equal(path.CurrentPath, vm.CurrentPath);
        Assert.Equal(0, catalog.ForceReloadCount);
    }

    [Fact]
    public async Task ResetModelPath_RefreshesDerivedFields()
    {
        var defaultPath = Path.Combine(Path.GetTempPath(), "flm-storage-default-" + Guid.NewGuid().ToString("N"));
        var path = new FakePath(Path.Combine(defaultPath, "models"), defaultPath);
        var catalog = new FakeCatalog([]);
        var vm = Create(path, new FakeCli(), catalog, new FakeValidation(), new RecordingNotifications());
        await vm.ActivateAsync();
        Assert.NotEqual(string.Empty, vm.PathWarning);

        await vm.ResetModelPathAsync();

        Assert.Equal(defaultPath, vm.CurrentPath);
        Assert.Equal(Path.Combine(defaultPath, "models"), vm.PackagesPath);
        Assert.Equal(string.Empty, vm.PathWarning);
        Assert.Contains("默认值", vm.PathSourceText);
        Assert.Equal(1, catalog.ForceReloadCount);
    }

    [Fact]
    public async Task VerifyAll_Timeout_ReportsWarningAndResetsState()
    {
        var cli = new FakeCli { CheckException = new TimeoutException("timed out") };
        var catalog = new FakeCatalog([InstalledModel("a:1b"), InstalledModel("b:1b")]);
        var notifications = new RecordingNotifications();
        var vm = Create(new FakePath(Path.Combine(Path.GetTempPath(), "flm-storage")), cli, catalog,
            new FakeValidation(), notifications);
        await vm.ActivateAsync();

        await vm.VerifyAllCommand.ExecuteAsync(null);

        Assert.False(vm.IsVerifying);
        var warning = Assert.Single(notifications.Messages, m => m.Kind == "warning");
        Assert.Contains("2 个模型校验未通过", warning.Title);
        Assert.DoesNotContain(notifications.Messages, m => m.Kind == "error");
    }

    [Fact]
    public async Task VerifyAll_CannotRunWhileAlreadyRunning()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cli = new FakeCli { CheckGate = gate.Task };
        var catalog = new FakeCatalog([InstalledModel("a:1b")]);
        var notifications = new RecordingNotifications();
        var vm = Create(new FakePath(Path.Combine(Path.GetTempPath(), "flm-storage")), cli, catalog,
            new FakeValidation(), notifications);
        await vm.ActivateAsync();
        Assert.True(vm.VerifyAllCommand.CanExecute(null));

        var running = vm.VerifyAllCommand.ExecuteAsync(null);
        await cli.CheckEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsVerifying);
        Assert.False(vm.VerifyAllCommand.CanExecute(null));

        gate.SetResult();
        await running;

        Assert.False(vm.IsVerifying);
        Assert.Contains(notifications.Messages, m => m.Kind == "success" && m.Title.Contains("1 个模型全部通过校验"));
    }

    [Fact]
    public async Task Activate_WhenCliValidationAndCatalogThrow_DegradesGracefully()
    {
        var cli = new FakeCli { VersionException = new InvalidOperationException("flm missing") };
        var catalog = new FakeCatalog([]) { GetException = new InvalidOperationException("list failed") };
        var validation = new FakeValidation { Exception = new InvalidOperationException("validate failed") };
        var vm = Create(new FakePath(Path.Combine(Path.GetTempPath(), "flm-storage")), cli, catalog, validation,
            new RecordingNotifications());

        await vm.ActivateAsync();

        Assert.Equal("—", vm.FlmVersion);
        Assert.Equal("—", vm.PlatformText);
        Assert.Empty(vm.DiskUsage);
        Assert.Equal(0, vm.InstalledCount);
        Assert.Equal("—", vm.TotalUsageText);
        Assert.False(vm.VerifyAllCommand.CanExecute(null));
    }

    private static ValidationReport Validation() => new()
    {
        Ready = true,
        Platform = "aie2p",
        HostPlatform = "windows",
        NpuDriverOk = true,
        Raw = "{}",
    };

    private static FlmModel InstalledModel(string tag) => new()
    {
        Tag = tag,
        Name = tag,
        Kind = FlmModelKind.Llm,
        IsInstalled = true,
        SizeBytes = 1_800_000_000,
        Labels = ["chat"],
    };

    private static StorageViewModel Create(
        FakePath path,
        FakeCli cli,
        FakeCatalog catalog,
        FakeValidation validation,
        RecordingNotifications notifications) =>
        new(
            path,
            cli,
            catalog,
            validation,
            notifications,
            new MemorySettings(),
            NullLogger<StorageViewModel>.Instance);

    // ---- test doubles ----

    private sealed class FakePath(string currentPath, string? defaultPath = null) : IModelPathService
    {
        public string CurrentPath { get; private set; } = currentPath;

        public ModelPathSource Source { get; private set; } = ModelPathSource.UserEnvironment;

        public string DefaultPath { get; } =
            defaultPath ?? Path.Combine(Path.GetTempPath(), "flm-storage-default");

        public int SetCalls { get; private set; }

        public Exception? SetException { get; set; }

        public Exception? ClearException { get; set; }

        public Task<string> SetPathAsync(string path, CancellationToken cancellationToken = default)
        {
            SetCalls++;
            if (SetException is not null)
            {
                throw SetException;
            }

            CurrentPath = path;
            Source = ModelPathSource.UserEnvironment;
            return Task.FromResult(path);
        }

        public Task ClearPathAsync(CancellationToken cancellationToken = default)
        {
            if (ClearException is not null)
            {
                throw ClearException;
            }

            CurrentPath = DefaultPath;
            Source = ModelPathSource.Default;
            return Task.CompletedTask;
        }

        public IReadOnlyDictionary<string, string> BuildChildEnvironment() =>
            new Dictionary<string, string>();
    }

    private sealed class FakeCli : IFlmCli
    {
        public Exception? VersionException { get; set; }

        public Exception? CheckException { get; set; }

        public Task? CheckGate { get; set; }

        public TaskCompletionSource CheckEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<FlmProcessResult> RunAsync(
            IReadOnlyList<string> arguments,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            if (arguments.Count > 0 && arguments[0] == "version")
            {
                if (VersionException is not null)
                {
                    throw VersionException;
                }

                return new FlmProcessResult(0, """{"version":"1.0.14"}""", string.Empty);
            }

            if (arguments.Count > 0 && arguments[0] == "check")
            {
                CheckEntered.TrySetResult();
                if (CheckGate is not null)
                {
                    await CheckGate.ConfigureAwait(false);
                }

                if (CheckException is not null)
                {
                    throw CheckException;
                }

                return new FlmProcessResult(0, "ok", string.Empty);
            }

            return new FlmProcessResult(1, string.Empty, "unexpected command");
        }

        public IFlmProcess Start(
            IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string>? environment = null) =>
            throw new NotSupportedException();
    }

    private sealed class FakeCatalog(IReadOnlyList<FlmModel> models) : IModelCatalog
    {
        public IReadOnlyList<FlmModel> Models { get; } = models;

        public IReadOnlyList<FlmModel> Installed => Models.Where(m => m.IsInstalled).ToList();

        public DateTimeOffset? LoadedAt => DateTimeOffset.Now;

        public string? LastError { get; set; }

        public int ForceReloadCount { get; private set; }

        public Exception? GetException { get; set; }

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<FlmModel>> GetAsync(
            bool forceReload = false,
            CancellationToken cancellationToken = default)
        {
            if (forceReload)
            {
                ForceReloadCount++;
            }

            if (GetException is not null)
            {
                throw GetException;
            }

            return Task.FromResult(Models);
        }
    }

    private sealed class FakeValidation : INpuValidationCache
    {
        public ValidationReport? Report { get; set; }

        public Exception? Exception { get; set; }

        public ValidationReport? Last => Report;

        public DateTimeOffset? LoadedAt => null;

        public string? Platform => Report?.Platform;

        public Task<ValidationReport?> GetAsync(bool force = false, CancellationToken cancellationToken = default)
        {
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Report);
        }
    }

    private sealed class MemorySettings : IAppSettingsStore
    {
        private AppSettings _current = new();

        public AppSettings Load() => Clone(_current);

        public void Save(AppSettings settings) => _current = Clone(settings);

        private static AppSettings Clone(AppSettings source) => new()
        {
            AudioConversionDirectory = source.AudioConversionDirectory,
            KeepConvertedAudio = source.KeepConvertedAudio,
        };
    }

    private sealed class RecordingNotifications : INotificationService
    {
        public List<(string Kind, string Title, string? Detail)> Messages { get; } = [];

        public event EventHandler<ToastMessage>? Raised
        {
            add { }
            remove { }
        }

        public void Info(string title, string? detail = null) => Messages.Add(("info", title, detail));

        public void Success(string title, string? detail = null) => Messages.Add(("success", title, detail));

        public void Warning(string title, string? detail = null) => Messages.Add(("warning", title, detail));

        public void Error(string title, string? detail = null) => Messages.Add(("error", title, detail));
    }
}
