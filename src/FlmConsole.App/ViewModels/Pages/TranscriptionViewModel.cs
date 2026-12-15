using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.Core.Audio;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

/// <summary>
/// One completed transcription, kept for the history table.
/// </summary>
public sealed record TranscriptionHistoryRow(
    string FileName,
    string Model,
    string Language,
    string Duration,
    string Elapsed,
    string Timestamp,
    bool WasStreamed);

/// <summary>
/// Turns audio files into text through <c>/v1/audio/transcriptions</c>.
/// </summary>
public sealed partial class TranscriptionViewModel : PageViewModel
{
    /// <summary>
    /// Formats the picker offers. The list is broader than what FLM decodes:
    /// the preprocessor converts m4a/aac/wma/mp4 and friends before upload, so
    /// they are accepted here as well.
    /// </summary>
    private const string AudioFileFilter =
        "音频文件|*.wav;*.wave;*.flac;*.mp3;*.ogg;*.oga;*.opus;*.m4a;*.m4b;*.mp4;*.mov;" +
        "*.3gp;*.3g2;*.aac;*.adts;*.wma;*.asf;*.aiff;*.aif;*.aifc;*.caf;*.w64;*.webm;*.mkv;*.mka" +
        "|所有文件|*.*";

    private const string SupportedFormatHint = "WAV、FLAC、MP3、Ogg、M4A、AAC、WMA、MP4 等";

    private readonly IFlmServerClient _client;
    private readonly IModelCatalog _catalog;
    private readonly INotificationService _notifications;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IAudioPreprocessor _audioPreprocessor;
    private readonly IFlmServerHost _serverHost;
    private readonly ILogger<TranscriptionViewModel> _logger;
    private CancellationTokenSource? _transcriptionCts;
    private Stopwatch? _transcriptionStopwatch;
    private DispatcherTimer? _elapsedTimer;
    private int _receivedSegments;
    private double? _npuPercent;
    private int _lastLoggedMinute;
    private string? _rawTranscript;
    private string? _activeModelTag;
    private bool _reloadingModels;

    public TranscriptionViewModel(
        IFlmServerClient client,
        IModelCatalog catalog,
        INotificationService notifications,
        IAppSettingsStore settingsStore,
        IAudioPreprocessor audioPreprocessor,
        IFlmServerHost serverHost,
        ILogger<TranscriptionViewModel> logger)
    {
        _client = client;
        _catalog = catalog;
        _notifications = notifications;
        _settingsStore = settingsStore;
        _audioPreprocessor = audioPreprocessor;
        _serverHost = serverHost;
        _logger = logger;

        // Assign the backing field: there is no UI bound yet, and saving the
        // value back here would be a pointless disk write at startup.
        _outputDirectory = settingsStore.Load().TranscriptionOutputDirectory;
    }

    // ---------------------------------------------------------------- inputs

    public ObservableCollection<FlmModel> AsrModels { get; } = [];

    [ObservableProperty]
    private FlmModel? _selectedModel;

    [ObservableProperty]
    private string? _audioFilePath;

    [ObservableProperty]
    private string _audioFileName = string.Empty;

    [ObservableProperty]
    private string _audioFileDetail = string.Empty;

    [ObservableProperty]
    private bool _hasAudioFile;

    [ObservableProperty]
    private string _language = "自动检测";

    [ObservableProperty]
    private string _responseFormat = "json";

    [ObservableProperty]
    private string _hotWords = string.Empty;

    /// <summary>
    /// Where completed transcripts are exported. Empty asks for a location on
    /// each export; a set directory writes straight through, with a numbered
    /// filename when one already exists.
    /// </summary>
    [ObservableProperty]
    private string _outputDirectory = string.Empty;

    [ObservableProperty]
    private bool _streamEnabled;

    [ObservableProperty]
    private int _chunkSizeMs = 1000;

    // ---------------------------------------------------------------- state

    [ObservableProperty]
    private string _transcript = string.Empty;

    [ObservableProperty]
    private bool _isTranscribing;

    [ObservableProperty]
    private string _statusText = "就绪";

    [ObservableProperty]
    private string _performanceText = "—";

    [ObservableProperty]
    private string _resultMeta = "尚未开始";

    [ObservableProperty]
    private bool _serverReady;

    [ObservableProperty]
    private bool _canStream;

    [ObservableProperty]
    private bool _hasResult;

    public ObservableCollection<TranscriptionHistoryRow> History { get; } = [];

    /// <summary>
    /// Set by the shell: hands the finished transcript to the chat page.
    /// </summary>
    public Action<string>? SendToChatRequested { get; set; }

    public IReadOnlyList<string> LanguageOptions { get; } =
    [
        "自动检测", "Chinese", "English", "Japanese", "Korean",
        "French", "German", "Spanish", "Russian", "Portuguese", "Italian",
    ];

    public IReadOnlyList<string> FormatOptions { get; } = ["json", "text", "verbose_json", "srt", "vtt"];

    public bool CanTranscribe => HasAudioFile && SelectedModel is not null && !IsTranscribing;

    /// <summary>The stream switch can only be changed when the model supports streaming and no job is running.</summary>
    public bool CanToggleStreaming => CanStream && !IsTranscribing;

    /// <summary>The chunk size row follows the stream switch, but is locked while transcribing.</summary>
    public bool CanEditChunkSize => StreamEnabled && !IsTranscribing;

    /// <summary>Live stopwatch for the shell's transcription card; null when idle.</summary>
    public TimeSpan? TranscriptionElapsed => _transcriptionStopwatch?.Elapsed;

    /// <summary>Segments received so far, for the shell's compact activity card.</summary>
    public int ReceivedSegments => _receivedSegments;

    /// <summary>True when the current request uses FLM's streaming ASR path.</summary>
    public bool IsStreamOutput { get; private set; }

    /// <summary>
    /// Latest NPU load from the shell. Whole-file Whisper emits no progress
    /// events, so a moving NPU percentage is the honest sign that work is
    /// actually happening.
    /// </summary>
    public void UpdateNpuLoad(double? percent) => _npuPercent = percent;

    // ---------------------------------------------------------------- lifecycle

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        await LoadAsrModelsAsync(cancellationToken).ConfigureAwait(true);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        // Pick up a model downloaded since the last visit; the catalogue itself
        // is cached, so this does not spawn flm list again.
        await LoadAsrModelsAsync(cancellationToken).ConfigureAwait(true);
        UpdateCommands();
    }

    public void SyncServerState(ServerState state)
    {
        ServerReady = state == ServerState.Running;
        UpdateCommands();
    }

    private async Task LoadAsrModelsAsync(CancellationToken cancellationToken)
    {
        // Shared catalogue: no process spawn, so opening this page is instant.
        // Only installed models can be loaded by flm serve.
        var models = (await _catalog.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(true))
            .Where(m => m.IsInstalled && m.IsSpeechRecognition)
            .ToList();

        var previous = SelectedModel?.Tag;
        var previousStream = StreamEnabled;
        _reloadingModels = true;
        try
        {
            AsrModels.Clear();
            foreach (var model in models)
            {
                AsrModels.Add(model);
            }

            // Keep the user's pick across reactivation; otherwise prefer a
            // streaming-capable model so the richer path is the default.
            SelectedModel = AsrModels.FirstOrDefault(m => m.Tag == previous)
                            ?? AsrModels.FirstOrDefault(m => m.SupportsStreamingTranscription)
                            ?? AsrModels.FirstOrDefault();

            // Clearing the list makes a bound ComboBox null its SelectedItem;
            // restore the user's streaming choice instead of defaulting back on.
            var supportsStreaming = SelectedModel?.SupportsStreamingTranscription ?? false;
            var wantStreaming = previous is null ? true : previousStream;
            StreamEnabled = supportsStreaming && wantStreaming;

            CanStream = supportsStreaming;
            StreamHint = BuildStreamHint(SelectedModel);
            UpdateCommands();
        }
        finally
        {
            _reloadingModels = false;
        }
    }

    partial void OnOutputDirectoryChanged(string value)
    {
        var settings = _settingsStore.Load();
        settings.TranscriptionOutputDirectory = value.Trim();
        _settingsStore.Save(settings);
    }

    [RelayCommand]
    private void BrowseOutputDirectory()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择转写输出目录",
            Multiselect = false,
        };

        if (Directory.Exists(OutputDirectory))
        {
            dialog.InitialDirectory = OutputDirectory;
        }

        if (dialog.ShowDialog() == true)
        {
            OutputDirectory = dialog.FolderName;
        }
    }

    partial void OnSelectedModelChanged(FlmModel? value)
    {
        CanStream = value?.SupportsStreamingTranscription ?? false;
        StreamHint = BuildStreamHint(value);

        if (_reloadingModels)
        {
            UpdateCommands();
            return;
        }

        if (!CanStream)
        {
            StreamEnabled = false;
        }
        else if (!IsTranscribing)
        {
            StreamEnabled = true;
        }

        UpdateCommands();
    }

    private static string BuildStreamHint(FlmModel? value) =>
        value switch
        {
            null => "未检测到已安装的语音模型",
            { SupportsStreamingTranscription: true } => "流式输出（边转边显示）",
            _ => "流式输出不可用：当前模型只支持整文件转写",
        };

    /// <summary>Label beside the streaming switch, explaining availability.</summary>
    [ObservableProperty]
    private string _streamHint = "流式输出（边转边显示）";

    partial void OnHasAudioFileChanged(bool value) => UpdateCommands();

    partial void OnCanStreamChanged(bool value) => OnPropertyChanged(nameof(CanToggleStreaming));

    partial void OnStreamEnabledChanged(bool value) => OnPropertyChanged(nameof(CanEditChunkSize));

    partial void OnIsTranscribingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanToggleStreaming));
        OnPropertyChanged(nameof(CanEditChunkSize));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        OnPropertyChanged(nameof(CanTranscribe));
        TranscribeCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private void BrowseAudio()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择音频文件",
            Filter = AudioFileFilter,
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() == true)
        {
            SetAudioFile(dialog.FileName);
        }
    }

    /// <summary>Accepts a dropped file.</summary>
    public void SetAudioFile(string path)
    {
        if (IsTranscribing)
        {
            return;
        }

        // Extensions lie: an m4a renamed to .wav is still AAC, and the server
        // sniffs the bytes. Decide by content instead of by suffix.
        AudioContainer container;
        try
        {
            container = AudioContainerSniffer.Detect(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Error("无法读取音频文件", ex.Message);
            return;
        }

        if (container is AudioContainer.Unknown)
        {
            _notifications.Warning("不支持的音频格式", $"无法识别这个文件的内容。支持 {SupportedFormatHint}。");
            return;
        }

        AudioFilePath = path;
        AudioFileName = Path.GetFileName(path);
        HasAudioFile = true;

        var extension = Path.GetExtension(path);
        var format = string.IsNullOrEmpty(extension)
            ? "音频"
            : extension.TrimStart('.').ToUpperInvariant();
        var megabytes = 0d;
        try
        {
            megabytes = new FileInfo(path).Length / 1024d / 1024d;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file was removed between sniffing and sizing; keep the pick usable.
        }

        AudioFileDetail = $"{format} · {megabytes:0.0} MB";
        ResetResultState();
        UpdateCommands();
    }

    private void ResetResultState()
    {
        Transcript = string.Empty;
        HasResult = false;
        ResultMeta = "尚未开始";
        StatusText = "就绪";
        PerformanceText = "—";
        IsStreamOutput = false;
        _rawTranscript = null;
        _receivedSegments = 0;
        _lastLoggedMinute = -1;
    }

    [RelayCommand]
    private void ClearAudio()
    {
        _transcriptionCts?.Cancel();
        AudioFilePath = null;
        AudioFileName = string.Empty;
        AudioFileDetail = string.Empty;
        HasAudioFile = false;
        ResetResultState();
    }

    [RelayCommand(CanExecute = nameof(CanTranscribe))]
    private async Task TranscribeAsync()
    {
        var audioPath = AudioFilePath;
        var model = SelectedModel;
        if (audioPath is null || model is null)
        {
            return;
        }

        var modelTag = model.Tag;
        IsTranscribing = true;
        HasResult = false;
        Transcript = string.Empty;
        _rawTranscript = null;
        StatusText = "准备中…";
        PerformanceText = "—";

        var useStream = StreamEnabled && model.SupportsStreamingTranscription;
        IsStreamOutput = useStream;
        ResultMeta = "准备中";

        _transcriptionCts = new CancellationTokenSource();
        _transcriptionStopwatch = Stopwatch.StartNew();
        var buffer = new System.Text.StringBuilder();
        _receivedSegments = 0;
        _lastLoggedMinute = -1;
        _activeModelTag = modelTag;

        _logger.LogInformation(
            "Transcription start: model={Model}, file={File}, size={SizeMb:0.0} MB",
            modelTag, AudioFileName, SafeFileSize(audioPath));

        try
        {
            // The page works from a stopped server: load the selected speech
            // model itself instead of making the user start it on the overview.
            if (!await EnsureServerAsync(model, _transcriptionCts.Token).ConfigureAwait(true))
            {
                StatusText = _transcriptionCts?.IsCancellationRequested == true ? "已取消" : "启动失败";
                return;
            }

            // FLM decodes wav/flac/mp3/ogg itself; anything else (m4a, aac,
            // wma, mp4...) is converted to 16 kHz mono WAV first, locally.
            if (_audioPreprocessor.NeedsConversion(audioPath))
            {
                StatusText = "正在转换音频…";
                ResultMeta = "音频转换中";
            }

            // Progress callbacks can still be in flight when the conversion
            // returns; gate them so a late one cannot overwrite "转写中…".
            var converting = 1;
            var conversionProgress = new Progress<double>(value =>
            {
                if (Volatile.Read(ref converting) == 1)
                {
                    StatusText = $"正在转换音频… {value:P0}";
                }
            });

            using var prepared = await _audioPreprocessor.PrepareAsync(
                audioPath, conversionProgress, _transcriptionCts.Token).ConfigureAwait(true);
            Volatile.Write(ref converting, 0);
            StatusText = "转写中…";
            ResultMeta = useStream ? "流式输出中" : "整文件转写中";
            StartElapsedTimer(useStream);

            var request = new TranscriptionRequest
            {
                FilePath = prepared.Path,
                Model = modelTag,
                ResponseFormat = ResponseFormat,
                Language = Language == "自动检测" ? null : Language,
                Prompt = string.IsNullOrWhiteSpace(HotWords) ? null : HotWords,
                Stream = useStream,
                ChunkSizeMs = ChunkSizeMs,
            };

            await foreach (var chunk in _client.TranscribeAsync(request, _transcriptionCts.Token).ConfigureAwait(true))
            {
                switch (chunk.Kind)
                {
                    case TranscriptionChunkKind.Delta:
                        buffer.Append(chunk.Text);
                        Transcript = buffer.ToString();
                        _receivedSegments++;
                        UpdateElapsedStatus(streaming: true);
                        break;

                    case TranscriptionChunkKind.Final:
                        Transcript = chunk.Text;
                        _rawTranscript = chunk.RawText;
                        break;

                    case TranscriptionChunkKind.Error:
                        _notifications.Error("转写失败", chunk.Text);
                        StatusText = "失败";
                        return;
                }
            }

            _transcriptionStopwatch.Stop();
            HasResult = !string.IsNullOrWhiteSpace(Transcript);
            StatusText = "完成";
            ResultMeta = $"{modelTag} · {(Language == "自动检测" ? "自动检测" : Language)} · " +
                         (useStream ? "流式输出" : "整文件");
            PerformanceText = useStream
                ? $"流式 · {_receivedSegments} 段 · 用时 {_transcriptionStopwatch.Elapsed.TotalSeconds:0.0}s"
                : $"整文件 · 用时 {_transcriptionStopwatch.Elapsed.TotalSeconds:0.0}s";

            History.Insert(0, new TranscriptionHistoryRow(
                AudioFileName,
                modelTag,
                Language == "自动检测" ? "自动" : Language,
                "—",
                $"{_transcriptionStopwatch.Elapsed.TotalSeconds:0.0}s",
                DateTime.Now.ToString("HH:mm") + (useStream ? " · 流式" : string.Empty),
                useStream));

            // A configured output directory means "save this for me"; an empty
            // one keeps the manual export behaviour.
            var savedPath = TryAutoSaveTranscript();

            _logger.LogInformation(
                "Transcription done: model={Model}, chars={Chars}, elapsed={Elapsed:0.0}s, saved={Saved}",
                modelTag, Transcript.Length, _transcriptionStopwatch.Elapsed.TotalSeconds, savedPath);
        }
        catch (OperationCanceledException) when (_transcriptionCts?.IsCancellationRequested == true)
        {
            StatusText = "已取消";
        }
        catch (OperationCanceledException ex)
        {
            // Not a user stop: the request died on its own. Report that instead
            // of the misleading "已取消".
            _logger.LogError(ex, "Transcription request was cancelled without a user request");
            _notifications.Error("转写中断", "请求在等待结果时被中断，详情见日志。");
            StatusText = "失败";
        }
        catch (AudioConversionException ex)
        {
            _logger.LogWarning(ex, "Audio conversion failed");
            _notifications.Error("音频转换失败", ex.Message);
            StatusText = "转换失败";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Audio file could not be read");
            _notifications.Error("无法读取音频文件", ex.Message);
            StatusText = "失败";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Transcription failed");
            _notifications.Error("转写失败", ex.Message);
            StatusText = "失败";
        }
        finally
        {
            StopElapsedTimer();
            IsTranscribing = false;
            _transcriptionCts?.Dispose();
            _transcriptionCts = null;
            _transcriptionStopwatch = null;
            _activeModelTag = null;
        }
    }

    /// <summary>
    /// Starts <c>flm serve</c> with the selected speech model when nothing is
    /// running, and waits when another start is already in flight. Never
    /// restarts a healthy server just to match the picker.
    /// </summary>
    private async Task<bool> EnsureServerAsync(FlmModel model, CancellationToken cancellationToken)
    {
        var modelTag = model.Tag;
        if (_serverHost.State == ServerState.Running)
        {
            // Running is not enough: Whisper only transcribes when serve was
            // started with -a, and a chat-only server has no ASR slot loaded.
            if (_serverHost.CurrentSettings is { AsrModel: { } asr } &&
                string.Equals(asr, modelTag, StringComparison.OrdinalIgnoreCase))
            {
                ServerReady = true;
                return true;
            }

            StatusText = "正在加载语音模型…";
            ResultMeta = "切换服务配置";
        }
        else if (_serverHost.State == ServerState.Starting)
        {
            StatusText = "等待服务启动…";
            if (!await WaitForServerAsync(cancellationToken).ConfigureAwait(true))
            {
                return false;
            }

            // Another start may have finished with a different (or no) ASR
            // slot; only reuse a server that carries the model we need.
            if (_serverHost.CurrentSettings is { AsrModel: { } runningAsr } &&
                string.Equals(runningAsr, modelTag, StringComparison.OrdinalIgnoreCase))
            {
                ServerReady = true;
                return true;
            }

            StatusText = "正在加载语音模型…";
            ResultMeta = "切换服务配置";
        }
        else
        {
            StatusText = "正在启动服务…";
            ResultMeta = "启动服务中";
        }

        // Keep whatever else the server was doing (chat, embedding, port) and
        // only add or replace the speech sidecar. StartAsync stops a running
        // server first, which is the only way FLM can gain an ASR model.
        var settings = (_serverHost.CurrentSettings ?? new ServeSettings()) with
        {
            AsrModel = modelTag,
            Port = _serverHost.CurrentSettings?.Port ?? _client.Options.Port,
            Host = _serverHost.CurrentSettings?.Host ?? _client.Options.Host,
        };

        _logger.LogInformation("Transcription needs serve: {Arguments}", string.Join(" ", settings.ToArguments()));

        var started = await _serverHost.StartAsync(settings, cancellationToken).ConfigureAwait(true);
        if (!started)
        {
            _notifications.Error("服务启动失败", "详情见「服务与 API」的日志");
            return false;
        }

        ServerReady = true;
        return true;
    }

    private async Task<bool> WaitForServerAsync(CancellationToken cancellationToken)
    {
        if (_serverHost.State == ServerState.Running)
        {
            ServerReady = true;
            return true;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnStateChanged(object? sender, ServerState state)
        {
            if (state == ServerState.Running)
            {
                completion.TrySetResult(true);
            }
            else if (state is ServerState.Stopped or ServerState.Failed)
            {
                completion.TrySetResult(false);
            }
        }

        _serverHost.StateChanged += OnStateChanged;
        try
        {
            // Re-check after subscribing: the state may have changed between
            // the first check and the += above.
            var current = _serverHost.State;
            if (current == ServerState.Running)
            {
                completion.TrySetResult(true);
            }
            else if (current is ServerState.Stopped or ServerState.Failed)
            {
                completion.TrySetResult(false);
            }

            var completed = await completion.Task
                .WaitAsync(TimeSpan.FromSeconds(120), cancellationToken).ConfigureAwait(true);

            ServerReady = completed;
            if (!completed)
            {
                _notifications.Error("服务启动失败", "详情见「服务与 API」的日志");
            }

            return completed;
        }
        catch (TimeoutException)
        {
            _notifications.Error("服务启动超时", "详情见「服务与 API」的日志");
            return false;
        }
        finally
        {
            _serverHost.StateChanged -= OnStateChanged;
        }
    }

    private void StartElapsedTimer(bool streaming)
    {
        StopElapsedTimer();
        if (System.Windows.Application.Current?.Dispatcher is not { } dispatcher)
        {
            return;
        }

        // Second-by-second elapsed time is real data; FLM exposes no progress
        // for a whole-file request, so this is the only honest liveness signal.
        _elapsedTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(1),
            DispatcherPriority.Background,
            (_, _) => UpdateElapsedStatus(streaming),
            dispatcher);
        _elapsedTimer.Start();
    }

    private void StopElapsedTimer()
    {
        _elapsedTimer?.Stop();
        _elapsedTimer = null;
    }

    private void UpdateElapsedStatus(bool streaming)
    {
        if (!IsTranscribing || _transcriptionStopwatch is null)
        {
            return;
        }

        var seconds = _transcriptionStopwatch.Elapsed.TotalSeconds;
        var load = _npuPercent is { } npu ? $" · NPU {npu:0}%" : string.Empty;
        StatusText = streaming
            ? $"流式转写中… {_receivedSegments} 段 · {seconds:0}s{load}"
            : $"转写中… {seconds:0}s{load}";

        // One durable line per minute: enough to prove the model is still
        // working when a long Whisper job has no other output.
        var minute = (int)(seconds / 60);
        if (minute > _lastLoggedMinute)
        {
            _lastLoggedMinute = minute;
            _logger.LogInformation(
                "Transcription still running: model={Model}, {Minutes} min, NPU={Npu}",
                _activeModelTag, minute, _npuPercent);
        }
    }

    /// <summary>Writes the finished transcript to the configured directory.</summary>
    private static double SafeFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length / 1_000_000d;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private string? TryAutoSaveTranscript()
    {
        var directory = OutputDirectory.Trim();
        if (directory.Length == 0 || string.IsNullOrWhiteSpace(Transcript))
        {
            return null;
        }

        return WriteTranscriptTo(directory);
    }

    private string? WriteTranscriptTo(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var content = BuildExportContent();
            var targetPath = NextAvailablePath(Path.Combine(
                directory,
                BuildExportFileName(AudioFileName, ExtensionFor(ResponseFormat))));
            File.WriteAllText(targetPath, content);
            return targetPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write transcript to {Directory}", directory);
            _notifications.Error("保存转写结果失败", ex.Message);
            return null;
        }
    }

    [RelayCommand]
    private void CancelTranscription() => _transcriptionCts?.Cancel();

    [RelayCommand]
    private void SendToChat()
    {
        if (!HasResult || string.IsNullOrWhiteSpace(Transcript))
        {
            return;
        }

        SendToChatRequested?.Invoke(Transcript);
    }

    [RelayCommand]
    private void CopyTranscript()
    {
        if (string.IsNullOrWhiteSpace(Transcript))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(Transcript);
            _notifications.Success("已复制到剪贴板");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _notifications.Warning("剪贴板被占用", "请稍后重试");
        }
    }

    [RelayCommand]
    private void ExportTranscript()
    {
        if (string.IsNullOrWhiteSpace(Transcript))
        {
            return;
        }

        var directory = OutputDirectory.Trim();
        if (directory.Length > 0)
        {
            // A configured folder exports without a dialog.
            var saved = WriteTranscriptTo(directory);
            if (saved is not null)
            {
                _notifications.Success("已导出", saved);
            }

            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出转写结果",
            FileName = BuildExportFileName(AudioFileName, ExtensionFor(ResponseFormat)),
            Filter = ResponseFormat switch
            {
                "srt" => "SRT 字幕|*.srt",
                "vtt" => "VTT 字幕|*.vtt",
                "text" => "文本文件|*.txt",
                _ => "JSON|*.json|文本文件|*.txt",
            },
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (WriteTranscriptFile(dialog.FileName))
        {
            _notifications.Success("已导出", dialog.FileName);
        }
    }

    private bool WriteTranscriptFile(string path)
    {
        try
        {
            File.WriteAllText(path, BuildExportContent());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write transcript to {Path}", path);
            _notifications.Error("保存转写结果失败", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Content matching the selected response format. JSON formats keep the
    /// server's raw response when it came back non-streamed; otherwise a
    /// minimal valid JSON object is produced so the .json extension is honest.
    /// </summary>
    private string BuildExportContent()
    {
        if (ResponseFormat is "json" or "verbose_json")
        {
            return !string.IsNullOrEmpty(_rawTranscript)
                ? _rawTranscript
                : JsonSerializer.Serialize(new { text = Transcript });
        }

        return Transcript;
    }

    private static string BuildExportFileName(string audioFileName, string extension)
    {
        var name = Path.GetFileNameWithoutExtension(audioFileName);
        return (string.IsNullOrWhiteSpace(name) ? "transcript" : name) + extension;
    }

    /// <summary>
    /// Keeps exports from overwriting each other: <c>meeting.json</c>,
    /// <c>meeting (2).json</c>, and so on.
    /// </summary>
    private static string NextAvailablePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);

        for (var index = 2; ; index++)
        {
            var candidate = Path.Combine(directory, $"{name} ({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string ExtensionFor(string format) => format switch
    {
        "srt" => ".srt",
        "vtt" => ".vtt",
        "json" or "verbose_json" => ".json",
        _ => ".txt",
    };
}
