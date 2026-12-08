using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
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
    private readonly ILogger<TranscriptionViewModel> _logger;
    private CancellationTokenSource? _transcriptionCts;

    public TranscriptionViewModel(
        IFlmServerClient client,
        IModelCatalog catalog,
        INotificationService notifications,
        IAppSettingsStore settingsStore,
        IAudioPreprocessor audioPreprocessor,
        ILogger<TranscriptionViewModel> logger)
    {
        _client = client;
        _catalog = catalog;
        _notifications = notifications;
        _settingsStore = settingsStore;
        _audioPreprocessor = audioPreprocessor;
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

    public bool CanTranscribe => ServerReady && HasAudioFile && SelectedModel is not null && !IsTranscribing;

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
        if (!CanStream)
        {
            StreamEnabled = false;
        }
        else if (!IsTranscribing)
        {
            StreamEnabled = true;
        }

        // Explain why streaming is unavailable rather than leaving a greyed-out
        // switch with no reason shown.
        StreamHint = value switch
        {
            null => "未检测到已安装的语音模型",
            { SupportsStreamingTranscription: true } => "流式输出（边转边显示）",
            _ => "流式输出不可用：当前模型只支持整文件转写",
        };

        UpdateCommands();
    }

    /// <summary>Label beside the streaming switch, explaining availability.</summary>
    [ObservableProperty]
    private string _streamHint = "流式输出（边转边显示）";

    partial void OnHasAudioFileChanged(bool value) => UpdateCommands();

    partial void OnIsTranscribingChanged(bool value) => UpdateCommands();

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
        var info = new FileInfo(path);
        var megabytes = info.Length / 1024d / 1024d;
        AudioFileDetail = $"{format} · {megabytes:0.0} MB";
        UpdateCommands();
    }

    [RelayCommand]
    private void ClearAudio()
    {
        _transcriptionCts?.Cancel();
        AudioFilePath = null;
        AudioFileName = string.Empty;
        AudioFileDetail = string.Empty;
        HasAudioFile = false;
        Transcript = string.Empty;
        HasResult = false;
        ResultMeta = "尚未开始";
        StatusText = "就绪";
        PerformanceText = "—";
    }

    [RelayCommand(CanExecute = nameof(CanTranscribe))]
    private async Task TranscribeAsync()
    {
        if (AudioFilePath is null || SelectedModel is null)
        {
            return;
        }

        IsTranscribing = true;
        HasResult = false;
        Transcript = string.Empty;
        StatusText = "转写中…";
        PerformanceText = "—";

        var useStream = StreamEnabled && CanStream;
        ResultMeta = useStream ? "流式输出中" : "整文件转写中";

        _transcriptionCts = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        var buffer = new System.Text.StringBuilder();
        var segmentCount = 0;

        try
        {
            // FLM decodes wav/flac/mp3/ogg itself; anything else (m4a, aac,
            // wma, mp4...) is converted to 16 kHz mono WAV first, locally.
            if (_audioPreprocessor.NeedsConversion(AudioFilePath))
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
                AudioFilePath, conversionProgress, _transcriptionCts.Token).ConfigureAwait(true);
            Volatile.Write(ref converting, 0);
            StatusText = "转写中…";
            ResultMeta = useStream ? "流式输出中" : "整文件转写中";

            var request = new TranscriptionRequest
            {
                FilePath = prepared.Path,
                Model = SelectedModel.Tag,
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
                        segmentCount++;
                        StatusText = $"流式转写中… {segmentCount} 段";
                        break;

                    case TranscriptionChunkKind.Final:
                        Transcript = chunk.Text;
                        break;

                    case TranscriptionChunkKind.Error:
                        _notifications.Error("转写失败", chunk.Text);
                        StatusText = "失败";
                        return;
                }
            }

            stopwatch.Stop();
            HasResult = !string.IsNullOrWhiteSpace(Transcript);
            StatusText = "完成";
            ResultMeta = $"{SelectedModel.Tag} · {(Language == "自动检测" ? "自动检测" : Language)} · " +
                         (useStream ? "流式输出" : "整文件");
            PerformanceText = useStream
                ? $"流式 · {segmentCount} 段 · 用时 {stopwatch.Elapsed.TotalSeconds:0.0}s"
                : $"整文件 · 用时 {stopwatch.Elapsed.TotalSeconds:0.0}s";

            History.Insert(0, new TranscriptionHistoryRow(
                AudioFileName,
                SelectedModel.Tag,
                Language == "自动检测" ? "自动" : Language,
                "—",
                $"{stopwatch.Elapsed.TotalSeconds:0.0}s",
                DateTime.Now.ToString("HH:mm") + (useStream ? " · 流式" : string.Empty),
                useStream));

            _notifications.Success("转写完成", $"共 {Transcript.Length} 字符");
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消";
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
            IsTranscribing = false;
            _transcriptionCts?.Dispose();
            _transcriptionCts = null;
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

        var extension = ExtensionFor(ResponseFormat);
        var fileName = BuildExportFileName(AudioFileName, extension);
        var directory = OutputDirectory.Trim();

        string targetPath;
        if (directory.Length > 0)
        {
            // A configured folder exports without a dialog; an invalid one is
            // reported here rather than silently falling back to a prompt.
            if (!Directory.Exists(directory))
            {
                _notifications.Error("输出目录不存在", directory);
                return;
            }

            targetPath = NextAvailablePath(Path.Combine(directory, fileName));
        }
        else
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出转写结果",
                FileName = fileName,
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

            targetPath = dialog.FileName;
        }

        try
        {
            File.WriteAllText(targetPath, Transcript);
            _notifications.Success("已导出", targetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Error("导出失败", ex.Message);
        }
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
