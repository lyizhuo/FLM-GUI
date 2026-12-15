using System.Collections.ObjectModel;
using System.Net;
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
    [NotifyPropertyChangedFor(nameof(ShowStopButton))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStopButton))]
    private bool _isStarting;

    /// <summary>Stop is offered while the server is running or still starting.</summary>
    public bool ShowStopButton => IsRunning || IsStarting;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _endpointText = "—";

    [ObservableProperty]
    private string _uptimeText = "—";

    [ObservableProperty]
    private int _queuedRequests;

    [ObservableProperty]
    private int _activeRequests;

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
        ApplyRunningSettingsIfAny();
        SyncServerState(_host.State);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        // The catalogue is cached, so this costs no process spawn. It matters
        // after a download: without it the pickers would keep showing the set
        // they saw when the page first opened.
        await LoadModelChoicesAsync(cancellationToken).ConfigureAwait(true);
        ApplyRunningSettingsIfAny();
        SyncServerState(_host.State);
    }

    /// <summary>
    /// A server started from the overview, transcription or translation page
    /// may be running with settings the form never saw. Mirror them into the
    /// form so the page does not display a configuration that is not in use.
    /// Only called on activation, never on state changes or user edits.
    /// </summary>
    private void ApplyRunningSettingsIfAny()
    {
        if (_host.State != ServerState.Running || _host.CurrentSettings is not { } running)
        {
            return;
        }

        ChatModel = ChatModelsSource.FirstOrDefault(m => m.Tag == running.ChatModel);
        AsrModel = AsrModelsSource.FirstOrDefault(m => m.Tag == running.AsrModel);
        EmbeddingModel = EmbeddingModelsSource.FirstOrDefault(m => m.Tag == running.EmbeddingModel);
        DecisionModel = DecisionModelsSource.FirstOrDefault(m => m.Tag == running.DecisionModel);
        Port = running.Port;
        HostName = running.Host;
        if (running.ContextLength is { } context && context > 0)
        {
            ContextLength = context;
        }

        if (PowerModes.Contains(running.PowerMode))
        {
            PowerMode = running.PowerMode;
        }

        QueueLength = running.QueueLength;
        MaxSockets = running.MaxSockets;
        CorsEnabled = running.Cors;
        QuietMode = running.Quiet;
        AutoModelEnabled = running.AutoModel;
        PrefixCacheEnabled = (running.PrefixSlots ?? 0) != 0;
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
        IsStarting = state == ServerState.Starting;
        StateText = state switch
        {
            ServerState.Running => "运行中",
            ServerState.Starting => "启动中",
            ServerState.Stopping => "停止中",
            ServerState.Failed => "启动失败",
            _ => "已停止",
        };

        // The status card must never read "—" while the form beside it shows a
        // real host and port; only a running server's settings can differ.
        RefreshEndpoint();

        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
    }

    partial void OnPortChanged(int value) => RefreshEndpoint();

    partial void OnHostNameChanged(string value) => RefreshEndpoint();

    private void RefreshEndpoint()
    {
        var running = IsRunning ? _host.CurrentSettings : null;
        var host = NormalizeHost(running?.Host ?? HostName);
        var port = running?.Port ?? Port;
        var urlHost = FormatHostForUrl(host);
        EndpointText = $"{urlHost}:{port}";
        BaseUrl = $"http://{urlHost}:{port}/v1";
    }

    /// <summary>Wildcard bind addresses are not navigable; show/use loopback instead.</summary>
    private static string NormalizeHost(string? host)
    {
        var value = (host ?? string.Empty).Trim();
        if (value.Length == 0 || value is "*" or "+")
        {
            return "127.0.0.1";
        }

        if (value.Length > 2 && value[0] == '[' && value[^1] == ']')
        {
            value = value[1..^1];
        }

        if (IPAddress.TryParse(value, out var address))
        {
            if (address.Equals(IPAddress.Any))
            {
                return "127.0.0.1";
            }

            if (address.Equals(IPAddress.IPv6Any))
            {
                return "::1";
            }
        }

        return value;
    }

    private static string FormatHostForUrl(string host) =>
        IPAddress.TryParse(host, out var address) &&
        address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{host}]"
            : host;

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private void UpdatePreview()
    {
        CommandPreview = BuildSettings().ToCommandLine();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (!CanStart())
        {
            return;
        }

        if (!ValidateConnectionSettings())
        {
            return;
        }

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
            else if (_host.State == ServerState.Stopped)
            {
                _notifications.Warning("服务启动已取消");
            }
            else
            {
                _notifications.Error("服务启动失败", "详情见服务日志");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("服务启动已取消");
            _notifications.Warning("服务启动已取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start the FLM server");
            AppendLog($"启动失败：{ex.Message}");
            _notifications.Error("服务启动失败", ex.Message);
        }
        finally
        {
            IsBusy = false;
            SyncServerState(_host.State);
        }
    }

    private bool CanStart() => !IsBusy && (_host.State is ServerState.Stopped or ServerState.Failed);

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        if (!CanStop())
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _host.StopAsync().ConfigureAwait(true);
            AppendLog("服务已停止");
            _notifications.Warning("服务已停止");
        }
        catch (OperationCanceledException)
        {
            _notifications.Warning("停止已取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop the FLM server");
            _notifications.Error("停止失败", ex.Message);
        }
        finally
        {
            IsBusy = false;
            SyncServerState(_host.State);
        }
    }

    private bool CanStop() => _host.State is (ServerState.Running or ServerState.Starting);

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private async Task RestartAsync()
    {
        if (!CanRestart())
        {
            return;
        }

        if (!ValidateConnectionSettings())
        {
            return;
        }

        IsBusy = true;
        try
        {
            AppendLog("重启服务…");
            await _host.StopAsync().ConfigureAwait(true);
            var settings = BuildSettings();
            var ok = await _host.StartAsync(settings).ConfigureAwait(true);
            if (ok)
            {
                _notifications.Success("服务已重启", settings.ToCommandLine());
            }
            else if (_host.State == ServerState.Stopped)
            {
                _notifications.Warning("服务重启已取消");
            }
            else
            {
                _notifications.Error("重启失败");
            }
        }
        catch (OperationCanceledException)
        {
            _notifications.Warning("服务重启已取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to restart the FLM server");
            _notifications.Error("重启失败", ex.Message);
        }
        finally
        {
            IsBusy = false;
            SyncServerState(_host.State);
        }
    }

    private bool CanRestart() => _host.State == ServerState.Running && !IsBusy;

    [RelayCommand]
    private async Task TestAsync()
    {
        try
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
        catch (OperationCanceledException)
        {
            _notifications.Warning("健康检查已取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Health check failed");
            _notifications.Error("无法连接服务", ex.Message);
        }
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
        QueuedRequests = snapshot?.QueuedRequests ?? 0;
        ActiveRequests = snapshot?.ActiveRequests ?? 0;
        AcceleratorBusy = snapshot?.AcceleratorBusy ?? false;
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
        Host = HostName.Trim(),
        ContextLength = ContextLength > 0 ? ContextLength : null,
        PowerMode = PowerMode,
        QueueLength = QueueLength,
        MaxSockets = MaxSockets,
        Cors = CorsEnabled,
        Quiet = QuietMode,
        AutoModel = AutoModelEnabled,
        PrefixSlots = PrefixCacheEnabled ? 8 : 0,
    };

    private bool ValidateConnectionSettings()
    {
        if (Port is < 1 or > 65535)
        {
            _notifications.Error("端口无效", "端口必须在 1–65535 之间。");
            return false;
        }

        if (!IsValidHost(HostName))
        {
            _notifications.Error("Host 无效", "Host 需为 localhost、IP 地址、主机名，或 * / 0.0.0.0。");
            return false;
        }

        return true;
    }

    private static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var value = host.Trim();
        if (value is "*" or "+" or "0.0.0.0" or "::")
        {
            return true;
        }

        if (value.IndexOfAny(['/', '\\', '?', '#', '@', ' ', '\t']) >= 0)
        {
            return false;
        }

        var candidate = value.StartsWith('[') && value.EndsWith(']') ? value[1..^1] : value;
        if (IPAddress.TryParse(candidate, out _))
        {
            return true;
        }

        return Uri.CheckHostName(candidate) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;
    }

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
