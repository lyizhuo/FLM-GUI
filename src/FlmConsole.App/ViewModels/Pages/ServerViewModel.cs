using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

public sealed record EndpointRow(string Method, string Path, string Description);

/// <summary>
/// Server configuration, live status, endpoints and the server log.
/// </summary>
public sealed partial class ServerViewModel : PageViewModel
{
    private readonly IFlmServerHost _host;
    private readonly IFlmServerClient _client;
    private readonly IModelCatalog _catalog;
    private readonly INotificationService _notifications;
    private readonly ILogger<ServerViewModel> _logger;

    /// <summary>FLM's stdout is read on a worker thread; log lines must land
    /// on the dispatcher before touching the bound collection.</summary>
    private readonly System.Windows.Threading.Dispatcher _dispatcher =
        System.Windows.Threading.Dispatcher.CurrentDispatcher;

    public ServerViewModel(
        IFlmServerHost host,
        IFlmServerClient client,
        IModelCatalog catalog,
        INotificationService notifications,
        ILogger<ServerViewModel> logger)
    {
        _host = host;
        _client = client;
        _catalog = catalog;
        _notifications = notifications;
        _logger = logger;

        _host.LogReceived += (_, line) => AppendLogFromAnyThread(line.Text);
        Endpoints = CreateEndpoints();
    }

    // ---------------------------------------------------------------- configuration

    public ObservableCollection<FlmModel> ChatModelsSource { get; } = [];

    public ObservableCollection<FlmModel> AsrModelsSource { get; } = [];

    public ObservableCollection<FlmModel> EmbeddingModelsSource { get; } = [];

    public ObservableCollection<FlmModel> DecisionModelsSource { get; } = [];

    [ObservableProperty]
    private FlmModel? _chatModel;

    [ObservableProperty]
    private FlmModel? _asrModel;

    [ObservableProperty]
    private FlmModel? _embeddingModel;

    [ObservableProperty]
    private FlmModel? _decisionModel;

    [ObservableProperty]
    private int _port = 52625;

    [ObservableProperty]
    private string _hostName = "127.0.0.1";

    [ObservableProperty]
    private int _contextLength = 32768;

    [ObservableProperty]
    private string _powerMode = "performance";

    [ObservableProperty]
    private int _queueLength = 10;

    [ObservableProperty]
    private int _maxSockets = 10;

    [ObservableProperty]
    private bool _corsEnabled = true;

    [ObservableProperty]
    private bool _prefixCacheEnabled = true;

    [ObservableProperty]
    private bool _autoModelEnabled;

    [ObservableProperty]
    private bool _quietMode = true;

    [ObservableProperty]
    private string _commandPreview = "flm serve";

    public IReadOnlyList<string> PowerModes { get; } = ["performance", "balanced", "powersaver", "turbo"];

    public IReadOnlyList<int> ContextOptions { get; } = [4096, 8192, 16384, 32768, 65536, 131072];

    // ---------------------------------------------------------------- status

    [ObservableProperty]
    private string _stateText = "已停止";

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _endpointText = "—";

    [ObservableProperty]
    private string _uptimeText = "—";

    [ObservableProperty]
    private int _queuedRequests;

    [ObservableProperty]
    private bool _acceleratorBusy;

    // ---------------------------------------------------------------- log & endpoints

    public ObservableCollection<string> LogLines { get; } = [];

    public ObservableCollection<EndpointRow> Endpoints { get; }

    [ObservableProperty]
    private string _baseUrl = "http://127.0.0.1:52625/v1";

    [ObservableProperty]
    private string _apiKey = "flm";

    // ---------------------------------------------------------------- lifecycle

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        await LoadModelChoicesAsync(cancellationToken).ConfigureAwait(true);
        SyncServerState(_host.State);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        // The catalogue is cached, so this costs no process spawn. It matters
        // after a download: without it the pickers would keep showing the set
        // they saw when the page first opened.
        await LoadModelChoicesAsync(cancellationToken).ConfigureAwait(true);
        SyncServerState(_host.State);
    }

    private async Task LoadModelChoicesAsync(CancellationToken cancellationToken)
    {
        var models = await _catalog.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(true);

        // flm serve can only load what is on disk; offering the rest would fail
        // at start time with an error the picker itself could have prevented.
        var installed = models.Where(m => m.IsInstalled).ToList();

        var previousChat = ChatModel?.Tag;
        Fill(ChatModelsSource, installed.Where(m => m.Kind is FlmModelKind.Llm or FlmModelKind.Vlm));
        ChatModel = ChatModelsSource.FirstOrDefault(m => m.Tag == previousChat);

        var previousAsr = AsrModel?.Tag;
        Fill(AsrModelsSource, installed.Where(m => m.IsSpeechRecognition));
        AsrModel = AsrModelsSource.FirstOrDefault(m => m.Tag == previousAsr);

        var previousEmbedding = EmbeddingModel?.Tag;
        Fill(EmbeddingModelsSource, installed.Where(m => m.Kind == FlmModelKind.Embedding));
        EmbeddingModel = EmbeddingModelsSource.FirstOrDefault(m => m.Tag == previousEmbedding);

        var previousDecision = DecisionModel?.Tag;
        Fill(DecisionModelsSource, installed.Where(m => m.Kind == FlmModelKind.Decision));
        DecisionModel = DecisionModelsSource.FirstOrDefault(m => m.Tag == previousDecision);

        static void Fill(ObservableCollection<FlmModel> target, IEnumerable<FlmModel> source)
        {
            target.Clear();
            foreach (var model in source)
            {
                target.Add(model);
            }
        }
    }

    /// <summary>The settings of the running server, or null when stopped.</summary>
    public ServeSettings? CurrentSettings => _host.CurrentSettings;

    public void SyncServerState(ServerState state)
    {
        IsRunning = state == ServerState.Running;
        StateText = state switch
        {
            ServerState.Running => "运行中",
            ServerState.Starting => "启动中",
            ServerState.Stopping => "停止中",
            ServerState.Failed => "启动失败",
            _ => "已停止",
        };

        if (_host.CurrentSettings is { } settings)
        {
            EndpointText = $"{settings.Host}:{settings.Port}";
            BaseUrl = $"http://{settings.Host}:{settings.Port}/v1";
        }

        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private void UpdatePreview()
    {
        CommandPreview = BuildSettings().ToCommandLine();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        IsBusy = true;
        try
        {
            var settings = BuildSettings();
            AppendLog($"启动：{settings.ToCommandLine()}");

            var ok = await _host.StartAsync(settings).ConfigureAwait(true);
            if (ok)
            {
                _notifications.Success("服务已启动", settings.ToCommandLine());
            }
            else
            {
                _notifications.Error("服务启动失败", "详情见服务日志");
            }
        }
        finally
        {
            IsBusy = false;
            SyncServerState(_host.State);
        }
    }

    private bool CanStart() => !IsRunning && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        IsBusy = true;
        try
        {
            await _host.StopAsync().ConfigureAwait(true);
            AppendLog("服务已停止");
            _notifications.Warning("服务已停止");
        }
        finally
        {
            IsBusy = false;
            SyncServerState(_host.State);
        }
    }

    private bool CanStop() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private async Task RestartAsync()
    {
        IsBusy = true;
        try
        {
            AppendLog("重启服务…");
            await _host.StopAsync().ConfigureAwait(true);
            var ok = await _host.StartAsync(BuildSettings()).ConfigureAwait(true);
            if (ok)
            {
                _notifications.Success("服务已重启");
            }
            else
            {
                _notifications.Error("重启失败");
            }
        }
        finally
        {
            IsBusy = false;
            SyncServerState(_host.State);
        }
    }

    private bool CanRestart() => IsRunning && !IsBusy;

    [RelayCommand]
    private async Task TestAsync()
    {
        var health = await _client.GetHealthAsync().ConfigureAwait(true);
        if (health is null)
        {
            _notifications.Error("无法连接服务", "请先启动服务模式");
            return;
        }

        if (!health.IsReady)
        {
            _notifications.Error($"服务返回 HTTP {health.StatusCode}", "进程在监听端口，但尚未就绪");
            return;
        }

        _notifications.Success(
            health.Version is { Length: > 0 } version
                ? $"服务在线（FLM v{version}）"
                : "服务在线",
            $"已应答 /v1/version（HTTP {health.StatusCode}）");
    }

    [RelayCommand]
    private void CopyBaseUrl() => CopyToClipboard(BaseUrl, "Base URL 已复制");

    [RelayCommand]
    private void CopyCommand() => CopyToClipboard(CommandPreview, "命令已复制");

    [RelayCommand]
    private void ClearLog() => LogLines.Clear();

    private void CopyToClipboard(string text, string message)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            _notifications.Success(message);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _notifications.Warning("剪贴板被占用", "请稍后重试");
        }
    }

    /// <summary>Refreshes the live counters from a device snapshot.</summary>
    public void ApplyDeviceSnapshot(DeviceSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        QueuedRequests = snapshot.QueuedRequests;
        AcceleratorBusy = snapshot.AcceleratorBusy;
    }

    private void AppendLogFromAnyThread(string line)
    {
        if (_dispatcher.HasShutdownStarted)
        {
            return;
        }

        // Device polling is once every two seconds and would otherwise be the
        // only thing visible in the log while a long job runs.
        if (line.Contains("/api/npu/status", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(() => AppendLog(line)));
            return;
        }

        AppendLog(line);
    }

    private void AppendLog(string line)
    {
        // Bound the buffer so a long-running server cannot grow memory forever.
        LogLines.Add($"{DateTime.Now:HH:mm:ss}  {line}");
        while (LogLines.Count > 500)
        {
            LogLines.RemoveAt(0);
        }

        // Keep model lifecycle lines in the durable log. The per-second
        // /api/npu/status requests stay in the in-memory view only, so they do
        // not bury "Transforming audio to text" or a load error.
        if (IsModelActivity(line))
        {
            _logger.LogInformation("serve: {Line}", line.Trim());
        }
    }

    private static bool IsModelActivity(string line)
    {
        if (string.IsNullOrWhiteSpace(line) ||
            line.Contains("/api/npu/status", StringComparison.Ordinal) ||
            line.Contains("/v1/version", StringComparison.Ordinal) ||
            line.Contains("/api/ps", StringComparison.Ordinal))
        {
            return false;
        }

        return line.Contains("Transforming audio", StringComparison.OrdinalIgnoreCase) ||
               line.Contains("Length of audio", StringComparison.OrdinalIgnoreCase) ||
               line.Contains("Loading model", StringComparison.OrdinalIgnoreCase) ||
               line.Contains("No asr model", StringComparison.OrdinalIgnoreCase) ||
               line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
               line.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
               line.Contains("failed", StringComparison.OrdinalIgnoreCase);
    }

    private ServeSettings BuildSettings() => new()
    {
        ChatModel = ChatModel?.Tag,
        AsrModel = AsrModel?.Tag,
        EmbeddingModel = EmbeddingModel?.Tag,
        DecisionModel = DecisionModel?.Tag,
        Port = Port,
        Host = HostName,
        ContextLength = ContextLength > 0 ? ContextLength : null,
        PowerMode = PowerMode,
        QueueLength = QueueLength,
        MaxSockets = MaxSockets,
        Cors = CorsEnabled,
        Quiet = QuietMode,
        AutoModel = AutoModelEnabled,
        PrefixSlots = PrefixCacheEnabled ? 8 : 0,
    };

    private static ObservableCollection<EndpointRow> CreateEndpoints() =>
    [
        new("POST", "/v1/chat/completions", "对话补全"),
        new("POST", "/v1/completions", "文本补全"),
        new("POST", "/v1/embeddings", "向量嵌入"),
        new("POST", "/v1/audio/transcriptions", "语音转写"),
        new("POST", "/v1/responses", "Responses API"),
        new("POST", "/v1/messages", "Anthropic 协议"),
        new("GET", "/v1/models", "模型清单"),
        new("GET", "/api/npu/status", "NPU 状态"),
        new("GET", "/v1/version", "版本与探活"),
        new("GET", "/api/ps", "驻留模型"),
    ];
}
