using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Http;
using FlmConsole.Core.Server;
using FlmConsole.Core.Update;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

/// <summary>
/// One model currently resident in the server.
/// </summary>
public sealed record LoadedModelRow(string Tag, string Role, string KindLabel, string Detail, bool IsBusy);

/// <summary>
/// The dashboard: hardware load, resident models, recent activity, versions.
/// </summary>
public sealed partial class OverviewViewModel(
    IFlmServerClient client,
    IFlmCli cli,
    IModelPathService modelPath,
    IUpdateService updates,
    ILogger<OverviewViewModel> logger) : PageViewModel
{
    public ObservableCollection<LoadedModelRow> LoadedModels { get; } = [];

    public ObservableCollection<string> RecentActivity { get; } = [];

    // ---------------------------------------------------------------- stats

    [ObservableProperty]
    private int _installedCount;

    [ObservableProperty]
    private int _catalogCount;

    [ObservableProperty]
    private double _installedRatio;

    [ObservableProperty]
    private string _installedFootprint = "—";

    [ObservableProperty]
    private string _serverHeadline = "已停止";

    [ObservableProperty]
    private bool _serverHealthy;

    [ObservableProperty]
    private string _serverEndpoint = "—";

    [ObservableProperty]
    private string _npuPercentText = "—";

    [ObservableProperty]
    private double _npuPercent;

    [ObservableProperty]
    private string _npuFootprint = "—";

    [ObservableProperty]
    private string _installedVersion = "—";

    [ObservableProperty]
    private string? _updateAvailableVersion;

    [ObservableProperty]
    private bool _hasUpdate;

    [ObservableProperty]
    private string _installLocation = "—";

    [ObservableProperty]
    private string _platformSummary = "—";

    [ObservableProperty]
    private string _modelDirectory = "—";

    public bool IsNpuAvailable { get; private set; }

    // ---------------------------------------------------------------- loading

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(
            LoadModelsAsync(cancellationToken),
            LoadVersionAsync(cancellationToken),
            LoadHardwareAsync(cancellationToken)).ConfigureAwait(true);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        await LoadHardwareAsync(cancellationToken).ConfigureAwait(true);
        await RefreshLoadedAsync(cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadModelsAsync(default).ConfigureAwait(true);
        await LoadVersionAsync(default).ConfigureAwait(true);
        await LoadHardwareAsync(default).ConfigureAwait(true);
    }

    private async Task LoadModelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            ModelDirectory = modelPath.CurrentPath;

            var result = await cli.RunAsync(["list", "--json", "--filter", "all"], TimeSpan.FromMinutes(2), cancellationToken)
                .ConfigureAwait(true);

            if (!result.Succeeded)
            {
                return;
            }

            var models = FlmModelParser.ParseList(result.StandardOutput);
            CatalogCount = models.Count;

            var installed = models.Where(m => m.IsInstalled).ToList();
            InstalledCount = installed.Count;
            InstalledRatio = models.Count == 0 ? 0 : (double)installed.Count / models.Count;

            var bytes = installed.Sum(m => m.SizeBytes);
            InstalledFootprint = bytes > 0 ? $"占用 {bytes / 1_000_000_000d:0.0} GB" : "占用 —";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Overview could not read the catalogue");
        }
    }

    private async Task LoadVersionAsync(CancellationToken cancellationToken)
    {
        var locator = new FlmLocator(Microsoft.Extensions.Logging.Abstractions.NullLogger<FlmLocator>.Instance);
        InstallLocation = locator.ExecutablePath ?? "未安装";

        var check = await updates.CheckAsync(cancellationToken).ConfigureAwait(true);
        InstalledVersion = check.InstalledVersion is { } v ? $"v{v}" : "未检测到";
        HasUpdate = check.UpdateAvailable;
        UpdateAvailableVersion = check.UpdateAvailable ? check.Latest?.Version : null;
    }

    private async Task LoadHardwareAsync(CancellationToken cancellationToken)
    {
        var validate = await cli.RunAsync(["validate", "--json"], TimeSpan.FromSeconds(60), cancellationToken)
            .ConfigureAwait(true);

        if (validate.Succeeded)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(validate.StandardOutput);
                var root = doc.RootElement;
                var platform = root.TryGetProperty("npu_platform", out var p) ? p.GetString() : null;
                var os = root.TryGetProperty("platform", out var o) ? o.GetString() : null;
                PlatformSummary = $"{os} · {platform}";
            }
            catch (System.Text.Json.JsonException)
            {
                // Validation printed something unexpected; leave the summary blank.
            }
        }

        await RefreshLoadedAsync(cancellationToken).ConfigureAwait(true);
    }

    private async Task RefreshLoadedAsync(CancellationToken cancellationToken)
    {
        var running = await client.GetRunningModelsAsync(cancellationToken).ConfigureAwait(true);

        LoadedModels.Clear();
        foreach (var model in running)
        {
            // "model-faker" is FLM's placeholder for a server with no chat model
            // loaded; showing it would read as a real resident model.
            if (model.Name.StartsWith("model-faker", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var kind = model.Family switch
            {
                "whisper-v3" or "r2t2" => "ASR",
                "embed-gemma" => "EMB",
                "d3" => "D3",
                _ => "LLM",
            };

            var size = model.SizeBytes > 0 ? $" · {model.SizeBytes / 1_000_000_000d:0.0} GB" : string.Empty;
            LoadedModels.Add(new LoadedModelRow(
                model.Name,
                kind,
                kind,
                $"{model.ParameterSize ?? "—"}{size}",
                IsBusy: false));
        }
    }

    /// <summary>Called by the shell when new device readings arrive.</summary>
    public void ApplyDeviceSnapshot(DeviceSnapshot? snapshot)
    {
        var npu = snapshot?.Npu;
        if (npu?.UtilizationPercent is { } percent)
        {
            IsNpuAvailable = true;
            NpuPercent = percent;
            NpuPercentText = $"{percent:0}%";

            var sharedGb = (npu.MemorySharedBytes ?? 0) / 1_000_000_000d;
            var queued = snapshot?.QueuedRequests ?? 0;
            NpuFootprint = $"共享内存 {sharedGb:0.0} GB · 队列 {queued}";
        }
        else
        {
            IsNpuAvailable = false;
            NpuPercent = 0;
            NpuPercentText = "—";
            NpuFootprint = "设备读数不可用";
        }
    }

    /// <summary>Called by the shell when the server process changes state.</summary>
    public void SyncServerState(ServerState state, ServeSettings? settings)
    {
        ServerHeadline = state switch
        {
            ServerState.Running => "运行中",
            ServerState.Starting => "启动中",
            ServerState.Stopping => "停止中",
            ServerState.Failed => "启动失败",
            _ => "已停止",
        };

        ServerHealthy = state == ServerState.Running;
        ServerEndpoint = settings is null ? "—" : $"{settings.Host}:{settings.Port}";

        if (state != ServerState.Running)
        {
            LoadedModels.Clear();
        }
    }

    /// <summary>Appends a line to the activity feed, keeping it short.</summary>
    public void RecordActivity(string line)
    {
        RecentActivity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {line}");
        while (RecentActivity.Count > 40)
        {
            RecentActivity.RemoveAt(RecentActivity.Count - 1);
        }
    }
}
