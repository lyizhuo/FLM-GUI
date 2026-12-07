using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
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
    private static readonly string[] SupportedExtensions =
        [".wav", ".mp3", ".flac", ".ogg", ".m4a", ".opus", ".wma", ".aac"];

    private readonly IFlmServerClient _client;
    private readonly IModelCatalog _catalog;
    private readonly INotificationService _notifications;
    private readonly ILogger<TranscriptionViewModel> _logger;
    private CancellationTokenSource? _transcriptionCts;

    public TranscriptionViewModel(
        IFlmServerClient client,
        IModelCatalog catalog,
        INotificationService notifications,
        ILogger<TranscriptionViewModel> logger)
    {
        _client = client;
        _catalog = catalog;
        _notifications = notifications;
        _logger = logger;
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
            Filter = "音频文件|*.wav;*.mp3;*.flac;*.ogg;*.m4a;*.opus;*.wma;*.aac|所有文件|*.*",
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
        var extension = Path.GetExtension(path);
        if (!SupportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            _notifications.Warning("不支持的音频格式", $"支持 {string.Join(", ", SupportedExtensions)}");
            return;
        }

        AudioFilePath = path;
        AudioFileName = Path.GetFileName(path);
        HasAudioFile = true;

        var info = new FileInfo(path);
        var megabytes = info.Length / 1024d / 1024d;
        AudioFileDetail = $"{extension.TrimStart('.').ToUpperInvariant()} · {megabytes:0.0} MB";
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
            var request = new TranscriptionRequest
            {
                FilePath = AudioFilePath,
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

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出转写结果",
            FileName = Path.GetFileNameWithoutExtension(AudioFileName) + ExtensionFor(ResponseFormat),
            Filter = ResponseFormat switch
            {
                "srt" => "SRT 字幕|*.srt",
                "vtt" => "VTT 字幕|*.vtt",
                "text" => "文本文件|*.txt",
                _ => "文本文件|*.txt|JSON|*.json",
            },
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, Transcript);
            _notifications.Success("已导出", dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications.Error("导出失败", ex.Message);
        }
    }

    private static string ExtensionFor(string format) => format switch
    {
        "srt" => ".srt",
        "vtt" => ".vtt",
        "json" => ".json",
        _ => ".txt",
    };
}
