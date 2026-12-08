using FlmConsole.Core.Models;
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
    IModelCatalog catalog,
    INpuValidationCache validation,
    IFlmServerHost serverHost,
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
    private string _npuLabel = "NPU 负载";

    /// <summary>False when FLM only reports NPU availability, not a percentage.</summary>
    [ObservableProperty]
    private bool _hasNpuUtilization;

    [ObservableProperty]
    private double _npuPercent;

    [ObservableProperty]
    private string _npuFootprint = "—";

    // ---- system-wide load (Windows counters, independent of FLM) ----

    [ObservableProperty]
    private string _cpuPercentText = "—";

    [ObservableProperty]
    private double _cpuPercent;

    [ObservableProperty]
    private bool _hasCpuUtilization;

    [ObservableProperty]
    private string _cpuFootprint = "—";

    [ObservableProperty]
    private string _gpuPercentText = "—";

    [ObservableProperty]
    private double _gpuPercent;

    [ObservableProperty]
    private bool _hasGpuUtilization;

    [ObservableProperty]
    private string _gpuFootprint = "—";

    [ObservableProperty]
    private string _memoryPercentText = "—";

    [ObservableProperty]
    private double _memoryPercent;

    [ObservableProperty]
    private bool _hasMemoryUtilization;

    [ObservableProperty]
    private string _memoryFootprint = "—";

    // ---- transcription activity (set by the shell every poll) ----

    [ObservableProperty]
    private string _transcriptionHeadline = "空闲";

    [ObservableProperty]
    private string _transcriptionDetail = "未开始";

    [ObservableProperty]
    private bool _isTranscriptionRunning;

    private string? _npuName;
    private bool _npuAvailable;
    private int _activeRequests;
    private int _queuedRequests;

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

    /// <summary>Whether FLM reports the NPU stack as usable.</summary>
    [ObservableProperty]
    private bool _npuReady;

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
        // The catalogue is cached, so a download completed on another page is
        // picked up here without spawning flm list again.
        await LoadModelsAsync(cancellationToken).ConfigureAwait(true);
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

            // Shared and cached: the dashboard and the other pages agree on one
            // snapshot, and reopening it costs nothing.
            var models = await catalog.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
            CatalogCount = models.Count;
            RebuildLaunchSlots();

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
        // Cached: this used to spawn a process on every visit to the dashboard.
        var report = await validation.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
        if (report is not null)
        {
            PlatformSummary = report.Summary;
            NpuReady = report.Ready;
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

    /// <summary>Called by the shell with Windows CPU/memory/iGPU/NPU readings.</summary>
    public void ApplySystemMetrics(SystemMetrics metrics)
    {
        _npuName = metrics.NpuName;
        if (metrics.NpuPercent is { } npu)
        {
            IsNpuAvailable = true;
            HasNpuUtilization = true;
            NpuLabel = "NPU 负载";
            NpuPercent = npu;
            NpuPercentText = $"{npu:0}%";
        }
        else if (metrics.NpuPresent)
        {
            IsNpuAvailable = true;
            HasNpuUtilization = false;
            NpuLabel = "NPU 状态";
            NpuPercent = 0;
            NpuPercentText = _activeRequests > 0 ? "占用" : "可用";
        }
        else
        {
            IsNpuAvailable = _npuAvailable;
            HasNpuUtilization = false;
            NpuLabel = "NPU 状态";
            NpuPercent = 0;
            NpuPercentText = _activeRequests > 0 ? "占用" : _npuAvailable ? "可用" : "—";
        }

        HasGpuUtilization = metrics.GpuPercent is not null;
        GpuPercent = metrics.GpuPercent ?? 0;
        GpuPercentText = metrics.GpuPercent is { } gpu ? $"{gpu:0}%" : "—";
        GpuFootprint = metrics.GpuName ?? "设备读数不可用";

        HasCpuUtilization = metrics.CpuPercent is not null;
        CpuPercent = metrics.CpuPercent ?? 0;
        CpuPercentText = metrics.CpuPercent is { } cpu ? $"{cpu:0}%" : "—";
        CpuFootprint = $"{Environment.ProcessorCount} 个逻辑处理器";

        HasMemoryUtilization = metrics.MemoryUsedPercent is not null;
        MemoryPercent = metrics.MemoryUsedPercent ?? 0;
        MemoryPercentText = metrics.MemoryUsedPercent is { } memory ? $"{memory:0}%" : "—";
        MemoryFootprint = metrics is { MemoryAvailableBytes: { } available, MemoryTotalBytes: { } total }
            ? $"可用 {available / 1_000_000_000d:0.0} GB / 共 {total / 1_000_000_000d:0.0} GB"
            : "设备读数不可用";

        RefreshNpuFootprint();
    }

    /// <summary>Called by the shell while the transcription page is working.</summary>
    public void ApplyTranscription(bool running, string? model, TimeSpan? elapsed, string status)
    {
        IsTranscriptionRunning = running;

        if (running)
        {
            TranscriptionHeadline = "转录中";
            TranscriptionDetail = status;
            return;
        }

        TranscriptionHeadline = "空闲";
        TranscriptionDetail = status switch
        {
            "完成" => "上次已完成",
            "失败" or "转换失败" or "启动失败" => "上次失败",
            _ => "未开始",
        };
    }

    /// <summary>Called by the shell when FLM's own device snapshot arrives.</summary>
    public void ApplyDeviceSnapshot(DeviceSnapshot? snapshot)
    {
        _npuAvailable = snapshot?.NpuAvailable ?? false;
        _activeRequests = snapshot?.ActiveRequests ?? 0;
        _queuedRequests = snapshot?.QueuedRequests ?? 0;

        // Utilization comes from Windows counters; the snapshot only adds the
        // availability and request counts that only FLM knows.
        if (!HasNpuUtilization)
        {
            NpuLabel = "NPU 状态";
            NpuPercentText = _activeRequests > 0 ? "占用" : (_npuAvailable || _npuName is not null ? "可用" : "—");
        }

        RefreshNpuFootprint();
    }

    private void RefreshNpuFootprint()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_npuName))
        {
            parts.Add(_npuName);
        }

        if (_activeRequests > 0)
        {
            parts.Add($"活动请求 {_activeRequests}");
        }

        if (_queuedRequests > 0)
        {
            parts.Add($"队列 {_queuedRequests}");
        }

        NpuFootprint = parts.Count > 0 ? string.Join(" · ", parts) : "设备读数不可用";
    }

    /// <summary>Called by the shell when the server process changes state.</summary>
    public void SyncServerState(ServerState state, ServeSettings? settings)
    {
        IsServerUp = state == ServerState.Running;
        LaunchHint = state switch
        {
            ServerState.Running => settings is null ? "服务运行中" : settings.ToCommandLine(),
            ServerState.Starting => "正在加载模型到 NPU，通常需要几秒",
            ServerState.Failed => "启动失败，详情见「服务与 API」的日志",
            ServerState.Stopping => "正在停止…",
            _ => "选好模型，一键启动",
        };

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

    // ---------------------------------------------------------------- launcher

    /// <summary>
    /// One picker per FLM model type. FLM keeps one model resident per type and
    /// lets several types run at once, so the launcher mirrors that instead of
    /// offering a fixed pair.
    /// </summary>
    public ObservableCollection<LaunchSlot> LaunchSlots { get; } = [];

    [ObservableProperty]
    private bool _canStartService;

    [ObservableProperty]
    private string _launchHint = "选好模型，一键启动";

    /// <summary>True while the serve process is up; drives the launcher buttons.</summary>
    [ObservableProperty]
    private bool _isServerUp;

    /// <summary>Rebuilds the slots from the shared catalogue.</summary>
    private void RebuildLaunchSlots()
    {
        var previous = LaunchSlots.ToDictionary(s => s.Key, s => s.SelectedChoice?.Model?.Tag);
        LaunchSlots.Clear();

        // Only types that have an installed model are worth a picker.
        foreach (var definition in LaunchSlotDefinitions)
        {
            var models = definition.Select(catalog.Installed);
            if (models.Count == 0)
            {
                continue;
            }

            var slot = new LaunchSlot(definition.Key, definition.Label, definition.Flag, definition.Hint);
            slot.SetModels(models);
            slot.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(LaunchSlot.SelectedChoice))
                {
                    UpdateCanStartService();
                }
            };

            // Keep the user's pick across a reactivation; fall back to
            // "不加载" if that tag is gone.
            if (previous.TryGetValue(definition.Key, out var tag) && tag is { Length: > 0 })
            {
                var choice = slot.Choices.FirstOrDefault(c => c.Model?.Tag == tag);
                if (choice is not null)
                {
                    slot.SelectedChoice = choice;
                }
            }

            LaunchSlots.Add(slot);
        }

        if (LaunchSlots.Count == 0)
        {
            LaunchHint = "没有已安装的模型，请先在「模型库」下载";
        }

        UpdateCanStartService();
    }

    /// <summary>
    /// FLM's four types. A vision model is an llm-kind model with image
    /// capability, so it shares the chat slot rather than having its own.
    /// </summary>
    private static readonly LaunchSlotDefinition[] LaunchSlotDefinitions =
    [
        new("llm", "对话", "model", "含视觉与翻译模型",
            list => list.Where(m => m.Kind is FlmModelKind.Llm or FlmModelKind.Vlm)),
        new("asr", "语音转写", "-a", "Whisper、R2T2",
            list => list.Where(m => m.IsSpeechRecognition)),
        new("embed", "向量嵌入", "-e", "/v1/embeddings",
            list => list.Where(m => m.Kind == FlmModelKind.Embedding)),
        new("decision", "决策", "--decision", "d3，System One",
            list => list.Where(m => m.Kind == FlmModelKind.Decision)),
    ];

    private void UpdateCanStartService()
    {
        CanStartService = LaunchSlots.Any(s => s.SelectedChoice is { IsNone: false });
        StartServiceCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStartService))]
    private async Task StartServiceAsync()
    {
        if (!CanStartService)
        {
            return;
        }

        var settings = new ServeSettings
        {
            ChatModel = LaunchSlots.FirstOrDefault(s => s.Flag == "model")?.SelectedModel?.Tag,
            AsrModel = LaunchSlots.FirstOrDefault(s => s.Flag == "-a")?.SelectedModel?.Tag,
            EmbeddingModel = LaunchSlots.FirstOrDefault(s => s.Flag == "-e")?.SelectedModel?.Tag,
            DecisionModel = LaunchSlots.FirstOrDefault(s => s.Flag == "--decision")?.SelectedModel?.Tag,
        };

        IsStartingService = true;
        try
        {
            RecordActivity($"启动：{settings.ToCommandLine()}");
            var ok = await serverHost.StartAsync(settings).ConfigureAwait(true);

            if (ok)
            {
                LaunchHint = "服务运行中 · " + settings.ToCommandLine();
            }
            else
            {
                LaunchHint = "启动失败，详情见「服务与 API」的日志";
            }
        }
        finally
        {
            IsStartingService = false;
            UpdateCanStartService();
        }
    }

    [RelayCommand]
    private async Task StopServiceAsync()
    {
        await serverHost.StopAsync().ConfigureAwait(true);
        LaunchHint = "服务已停止";
        UpdateCanStartService();
    }

    [RelayCommand]
    private void OpenServerPage() => NavigateToServer?.Invoke();

    /// <summary>Set by the shell so the launcher can jump to the server page.</summary>
    public Action? NavigateToServer { get; set; }

    [ObservableProperty]
    private bool _isStartingService;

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
