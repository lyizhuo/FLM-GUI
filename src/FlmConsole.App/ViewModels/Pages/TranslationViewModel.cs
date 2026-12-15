using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using FlmConsole.Core.Translation;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

/// <summary>
/// Editable sampling settings for translation requests. Values match what FLM
/// actually reads from <c>/v1/chat/completions</c>; blank fields mean the
/// server's own default.
/// </summary>
public sealed partial class TranslationParameters : ObservableObject
{
    public const double DefaultTemperature = 0.7;
    public const double DefaultTopP = 0.6;
    public const int DefaultTopK = 20;
    public const double DefaultRepetitionPenalty = 1.05;

    [ObservableProperty]
    private double _temperature = DefaultTemperature;

    [ObservableProperty]
    private double _topP = DefaultTopP;

    [ObservableProperty]
    private int _topK = DefaultTopK;

    [ObservableProperty]
    private double _repetitionPenalty = DefaultRepetitionPenalty;

    [ObservableProperty]
    private string _maxTokensText = string.Empty;

    [ObservableProperty]
    private string _seedText = string.Empty;

    public string TemperatureText
    {
        get => Temperature.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (TryParseDouble(value, out var parsed))
            {
                Temperature = Math.Clamp(parsed, 0, 2);
            }

            OnPropertyChanged();
        }
    }

    public string TopPText
    {
        get => TopP.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (TryParseDouble(value, out var parsed))
            {
                TopP = Math.Clamp(parsed, 0, 1);
            }

            OnPropertyChanged();
        }
    }

    public string TopKText
    {
        get => TopK.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                TopK = Math.Clamp(parsed, -1, 100);
            }

            OnPropertyChanged();
        }
    }

    public string RepetitionPenaltyText
    {
        get => RepetitionPenalty.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            if (TryParseDouble(value, out var parsed))
            {
                RepetitionPenalty = Math.Clamp(parsed, 0.01, 2);
            }

            OnPropertyChanged();
        }
    }

    public int ChangedCount
    {
        get
        {
            var count = 0;
            if (Math.Abs(Temperature - DefaultTemperature) > 0.001) count++;
            if (Math.Abs(TopP - DefaultTopP) > 0.001) count++;
            if (TopK != DefaultTopK) count++;
            if (Math.Abs(RepetitionPenalty - DefaultRepetitionPenalty) > 0.001) count++;
            if (MaxTokens is not null) count++;
            if (Seed is not null) count++;
            return count;
        }
    }

    public string BadgeText => ChangedCount == 0 ? "默认" : $"{ChangedCount} 项修改";

    public int? MaxTokens
    {
        get
        {
            var value = ReadOptionalInt(MaxTokensText);
            return value is > 0 ? value : null;
        }
    }

    public int? Seed =>
        ReadOptionalInt(SeedText);

    public void Reset()
    {
        Temperature = DefaultTemperature;
        TopP = DefaultTopP;
        TopK = DefaultTopK;
        RepetitionPenalty = DefaultRepetitionPenalty;
        MaxTokensText = string.Empty;
        SeedText = string.Empty;
        NotifyBadge();
    }

    public void NotifyBadge()
    {
        OnPropertyChanged(nameof(ChangedCount));
        OnPropertyChanged(nameof(BadgeText));
    }

    partial void OnTemperatureChanged(double value)
    {
        OnPropertyChanged(nameof(TemperatureText));
        NotifyBadge();
    }

    partial void OnTopPChanged(double value)
    {
        OnPropertyChanged(nameof(TopPText));
        NotifyBadge();
    }

    partial void OnTopKChanged(int value)
    {
        OnPropertyChanged(nameof(TopKText));
        NotifyBadge();
    }

    partial void OnRepetitionPenaltyChanged(double value)
    {
        OnPropertyChanged(nameof(RepetitionPenaltyText));
        NotifyBadge();
    }

    partial void OnMaxTokensTextChanged(string value) => NotifyBadge();

    partial void OnSeedTextChanged(string value) => NotifyBadge();

    private static bool TryParseDouble(string? text, out double value) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);

    private static int? ReadOptionalInt(string text) =>
        int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}

/// <summary>
/// One completed translation, kept for the page's in-memory history.
/// </summary>
public sealed partial class TranslationHistoryRow : ObservableObject
{
    public required string Source { get; init; }

    public required string Result { get; init; }

    public required string TargetLanguage { get; init; }

    public required string Model { get; init; }

    public required string Time { get; init; }

    public required string TargetAbbreviation { get; init; }

    public string Heading => $"→ {TargetLanguage}";

    public string SourcePreview => SingleLine(Source);

    public string ResultPreview => SingleLine(Result);

    private static string SingleLine(string text)
    {
        var flattened = text.Replace('\r', ' ').Replace('\n', ' ');
        return flattened.Length <= 120 ? flattened : flattened[..120] + "…";
    }
}

/// <summary>
/// Dedicated single-turn translation through Hy-MT2/Hy-MT3. The request is
/// always one fixed system instruction plus one user message containing only
/// the source text, exactly as the model cards require.
/// </summary>
public sealed partial class TranslationViewModel : PageViewModel
{
    private readonly IFlmServerClient _client;
    private readonly IModelCatalog _catalog;
    private readonly IFlmServerHost _serverHost;
    private readonly INotificationService _notifications;
    private readonly ILogger<TranslationViewModel> _logger;
    private CancellationTokenSource? _generationCts;
    private bool _reloadingModels;

    public TranslationViewModel(
        IFlmServerClient client,
        IModelCatalog catalog,
        IFlmServerHost serverHost,
        INotificationService notifications,
        ILogger<TranslationViewModel> logger)
    {
        _client = client;
        _catalog = catalog;
        _serverHost = serverHost;
        _notifications = notifications;
        _logger = logger;
    }

    // ---------------------------------------------------------------- models

    public ObservableCollection<FlmModel> TranslationModels { get; } = [];

    [ObservableProperty]
    private FlmModel? _selectedModel;

    [ObservableProperty]
    private bool _hasTranslationModels;

    // ---------------------------------------------------------------- input

    public ObservableCollection<TranslationLanguage> Languages { get; } = [];

    [ObservableProperty]
    private TranslationLanguage? _selectedLanguage;

    [ObservableProperty]
    private string _languageSearch = string.Empty;

    [ObservableProperty]
    private bool _isLanguageListOpen;

    [ObservableProperty]
    private string _sourceText = string.Empty;

    [ObservableProperty]
    private string _resultText = string.Empty;

    [ObservableProperty]
    private bool _hasResult;

    [ObservableProperty]
    private bool _isTranslating;

    [ObservableProperty]
    private bool _isParametersOpen;

    [ObservableProperty]
    private bool _serverReady;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _resultMeta = string.Empty;

    /// <summary>
    /// Set when the current reply came back empty. The placeholder must then
    /// say so instead of claiming "译文会显示在这里" over an empty pane.
    /// </summary>
    [ObservableProperty]
    private bool _hasEmptyReply;

    public TranslationParameters Parameters { get; } = new();

    public ObservableCollection<TranslationHistoryRow> History { get; } = [];

    public string SourceCountText => $"{SourceText.Length} 字符";

    public string RunLabel => IsTranslating ? "翻译中…" : "翻译";

    public bool CanClearSource => SourceText.Length > 0 || ResultText.Length > 0;

    public bool HasHistory => History.Count > 0;

    public bool ShowResultPlaceholder =>
        !HasResult && !IsTranslating && ResultText.Length == 0;

    public bool CanTranslate =>
        HasTranslationModels &&
        SelectedModel is not null &&
        !IsTranslating &&
        !string.IsNullOrWhiteSpace(SourceText);

    // ---------------------------------------------------------------- lifecycle

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        await LoadModelsAsync(cancellationToken).ConfigureAwait(true);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        // The shared catalogue is cached, so this is cheap and picks up models
        // installed or removed since the last visit.
        await LoadModelsAsync(cancellationToken).ConfigureAwait(true);
    }

    public void SyncServerState(ServerState state)
    {
        ServerReady = state == ServerState.Running;
        UpdateCommands();
    }

    private async Task LoadModelsAsync(CancellationToken cancellationToken)
    {
        var models = (await _catalog.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(true))
            .Where(m => m.IsInstalled && m.IsTranslation)
            .ToList();

        // A running serve process uses one LLM slot, so only the installed
        // translation models are eligible here; chat models are excluded.
        var previous = SelectedModel?.Tag;
        _reloadingModels = true;
        try
        {
            TranslationModels.Clear();
            foreach (var model in models)
            {
                TranslationModels.Add(model);
            }

            HasTranslationModels = TranslationModels.Count > 0;
            SelectedModel = TranslationModels.FirstOrDefault(m => m.Tag == previous)
                            ?? TranslationModels.FirstOrDefault(m => m.Tag.Contains("hy-mt3", StringComparison.OrdinalIgnoreCase))
                            ?? TranslationModels.FirstOrDefault();
        }
        finally
        {
            _reloadingModels = false;
        }

        RebuildLanguageList();
        UpdateCommands();
    }

    partial void OnSelectedModelChanged(FlmModel? value)
    {
        if (!_reloadingModels)
        {
            RebuildLanguageList();
        }

        UpdateCommands();
    }

    partial void OnLanguageSearchChanged(string value) => ApplyLanguageFilter();

    partial void OnSelectedLanguageChanged(TranslationLanguage? value)
    {
        UpdateResultMeta();
    }

    partial void OnSourceTextChanged(string value)
    {
        OnPropertyChanged(nameof(SourceCountText));
        OnPropertyChanged(nameof(CanClearSource));
        UpdateCommands();
    }

    partial void OnResultTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanClearSource));
        OnPropertyChanged(nameof(ShowResultPlaceholder));
    }

    partial void OnIsTranslatingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowResultPlaceholder));
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(RunLabel));
        TranslateCommand.NotifyCanExecuteChanged();
    }

    private void RebuildLanguageList()
    {
        if (SelectedModel is { } model)
        {
            var available = TranslationLanguageCatalog.For(model);
            var previous = SelectedLanguage?.Abbreviation;
            SelectedLanguage = available.FirstOrDefault(l => l.Abbreviation == previous)
                               ?? available.FirstOrDefault(l => l.Abbreviation == "en")
                               ?? available.FirstOrDefault();
        }

        LanguageSearch = string.Empty;
        ApplyLanguageFilter();
        UpdateResultMeta();
    }

    private void ApplyLanguageFilter()
    {
        Languages.Clear();
        foreach (var language in TranslationLanguageCatalog.Search(SelectedModel, LanguageSearch))
        {
            Languages.Add(language);
        }

        OnPropertyChanged(nameof(SearchHasNoResults));
        // Keep the user's target while filtering: typing "日" should not
        // silently change the destination header.
        if (SelectedLanguage is null && Languages.Count > 0)
        {
            SelectedLanguage = Languages[0];
        }
    }

    public bool SearchHasNoResults => Languages.Count == 0 && LanguageSearch.Trim().Length > 0;

    // ---------------------------------------------------------------- language picker

    [RelayCommand]
    private void CloseLanguageList() => IsLanguageListOpen = false;

    [RelayCommand]
    private void PickLanguage(TranslationLanguage? language)
    {
        if (language is null)
        {
            return;
        }

        SelectedLanguage = language;
        IsLanguageListOpen = false;
        LanguageSearch = string.Empty;
    }

    [RelayCommand]
    private void OpenLanguageList()
    {
        IsLanguageListOpen = true;
    }

    /// <summary>
    /// The picker shows all supported targets again after a previous filter.
    /// </summary>
    partial void OnIsLanguageListOpenChanged(bool value)
    {
        if (value)
        {
            IsParametersOpen = false;
            LanguageSearch = string.Empty;
            ApplyLanguageFilter();
        }
    }

    // ---------------------------------------------------------------- parameters

    [RelayCommand]
    private void ToggleParameters()
    {
        IsParametersOpen = !IsParametersOpen;
        if (IsParametersOpen)
        {
            IsLanguageListOpen = false;
        }
    }

    [RelayCommand]
    private void CloseParameters() => IsParametersOpen = false;

    [RelayCommand]
    private void ResetParameters()
    {
        Parameters.Reset();
        _notifications.Info("已恢复推荐值");
    }

    // ---------------------------------------------------------------- request

    [RelayCommand(CanExecute = nameof(CanTranslate))]
    private async Task TranslateAsync()
    {
        var model = SelectedModel;
        var language = SelectedLanguage;
        if (model is null || language is null || string.IsNullOrWhiteSpace(SourceText))
        {
            return;
        }

        // Snapshot the request inputs: editing the box during streaming must
        // not change the prompt already in flight or the history metadata.
        var source = SourceText.Trim();
        var modelTag = model.Tag;

        IsTranslating = true;
        IsLanguageListOpen = false;
        IsParametersOpen = false;
        PrepareResult();
        StatusText = "正在翻译…";

        _generationCts = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            if (!await EnsureServerAsync(model, _generationCts.Token).ConfigureAwait(true))
            {
                StatusText = _generationCts?.IsCancellationRequested == true ? "已停止" : "启动失败";
                return;
            }

            var request = new ChatRequest
            {
                Model = modelTag,
                // The model is single-turn and FLM rejects assistant messages;
                // the official format is a pinned instruction plus source text.
                Messages =
                [
                    new ChatMessage
                    {
                        Role = "system",
                        Content = TranslationLanguageCatalog.BuildSystemPrompt(model, language),
                    },
                    new ChatMessage { Role = "user", Content = source },
                ],
                Stream = true,
                StreamOptions = new ChatStreamOptions { IncludeUsage = true },
                Temperature = Parameters.Temperature,
                TopP = Parameters.TopP,
                TopK = Parameters.TopK,
                RepetitionPenalty = Parameters.RepetitionPenalty,
                MaxTokens = Parameters.MaxTokens,
                Seed = Parameters.Seed,
            };

            var buffer = new System.Text.StringBuilder();
            int? completionTokens = null;
            string? error = null;

            await foreach (var chunk in _client.StreamChatAsync(request, _generationCts.Token).ConfigureAwait(true))
            {
                switch (chunk.Kind)
                {
                    case ChatChunkKind.Text when chunk.Text is { } delta:
                        buffer.Append(delta);
                        ResultText = buffer.ToString();
                        break;
                    case ChatChunkKind.Usage:
                        completionTokens = chunk.CompletionTokens;
                        break;
                    case ChatChunkKind.Error:
                        error = chunk.Text;
                        break;
                }
            }

            if (error is not null)
            {
                StatusText = "失败";
                _notifications.Error("翻译失败", error);
                return;
            }

            stopwatch.Stop();
            var reply = buffer.ToString().Trim();
            ResultText = reply;
            HasResult = reply.Length > 0;
            HasEmptyReply = reply.Length == 0;
            StatusText = HasResult ? "完成" : "没有返回内容";
            var tokens = completionTokens is null ? string.Empty : $" · {completionTokens} tokens";
            ResultMeta = $"目标：{language.ChineseName} · 用时 {stopwatch.Elapsed.TotalSeconds:0.0}s{tokens}";

            if (reply.Length > 0)
            {
                History.Insert(0, new TranslationHistoryRow
                {
                    Source = source,
                    Result = reply,
                    TargetLanguage = language.ChineseName,
                    TargetAbbreviation = language.Abbreviation,
                    Model = modelTag,
                    Time = DateTime.Now.ToString("HH:mm"),
                });
                OnPropertyChanged(nameof(HasHistory));
            }

            _logger.LogInformation(
                "Translation done: model={Model}, target={Target}, chars={Chars}, tokens={Tokens}, elapsed={Elapsed:0.0}s",
                modelTag, language.EnglishName, source.Length, completionTokens,
                stopwatch.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) when (_generationCts?.IsCancellationRequested == true)
        {
            StatusText = "已停止";
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "Translation request was cancelled without a user request");
            _notifications.Error("翻译中断", "请求在等待结果时被中断，详情见日志。");
            StatusText = "失败";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Translation failed");
            _notifications.Error("翻译失败", ex.Message);
            StatusText = "失败";
        }
        finally
        {
            IsTranslating = false;
            _generationCts?.Dispose();
            _generationCts = null;
        }
    }

    [RelayCommand]
    private void Stop() => _generationCts?.Cancel();

    /// <summary>
    /// Translation shares FLM's single LLM slot with chat. A running server
    /// with the same model is reused; any other LLM makes `flm serve` restart,
    /// keeping the ASR/embedding/decision sidecars and port.
    /// </summary>
    private async Task<bool> EnsureServerAsync(FlmModel model, CancellationToken cancellationToken)
    {
        if (_serverHost.State == ServerState.Running)
        {
            if (_serverHost.CurrentSettings is { ChatModel: { } chat } &&
                string.Equals(chat, model.Tag, StringComparison.OrdinalIgnoreCase))
            {
                ServerReady = true;
                return true;
            }

            StatusText = "正在切换翻译模型…";
        }
        else if (_serverHost.State == ServerState.Starting)
        {
            if (!await WaitForServerAsync(cancellationToken).ConfigureAwait(true))
            {
                return false;
            }

            // Another LLM may have started while we were waiting. A server
            // running a different chat model must be restarted for translation.
            if (_serverHost.CurrentSettings is { ChatModel: { } runningModel } &&
                string.Equals(runningModel, model.Tag, StringComparison.OrdinalIgnoreCase))
            {
                ServerReady = true;
                return true;
            }

            StatusText = "正在切换翻译模型…";
        }
        else
        {
            StatusText = "正在启动服务…";
        }

        var settings = (_serverHost.CurrentSettings ?? new ServeSettings()) with
        {
            ChatModel = model.Tag,
            Port = _serverHost.CurrentSettings?.Port ?? _client.Options.Port,
            Host = _serverHost.CurrentSettings?.Host ?? _client.Options.Host,
        };

        _logger.LogInformation("Translation needs serve: {Arguments}", string.Join(" ", settings.ToArguments()));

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

            return await completion.Task
                .WaitAsync(TimeSpan.FromSeconds(120), cancellationToken).ConfigureAwait(true);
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

    // ---------------------------------------------------------------- editor actions

    private void UpdateResultMeta()
    {
        if (SelectedLanguage is null)
        {
            ResultMeta = string.Empty;
        }
        else if (!HasResult && !IsTranslating)
        {
            ResultMeta = $"目标：{SelectedLanguage.ChineseName}";
        }
    }

    private void PrepareResult()
    {
        HasResult = false;
        HasEmptyReply = false;
        ResultText = string.Empty;
        UpdateResultMeta();
    }

    [RelayCommand]
    private void ClearSource()
    {
        SourceText = string.Empty;
        if (!IsTranslating)
        {
            PrepareResult();
        }
    }

    [RelayCommand]
    private void LoadHistory(TranslationHistoryRow? row)
    {
        if (row is null)
        {
            return;
        }

        SourceText = row.Source;
        ResultText = row.Result;
        HasResult = true;
        HasEmptyReply = false;
        StatusText = "历史记录";
        ResultMeta = $"目标：{row.TargetLanguage}";

        var available = TranslationLanguageCatalog.For(SelectedModel);
        var language = available.FirstOrDefault(l => l.Abbreviation == row.TargetAbbreviation);

        // Hy-MT2 spells Traditional Chinese as zh-Hant while Hy-MT3 uses
        // zh-TR; accept either so history from the other family still loads.
        if (language is null && row.TargetAbbreviation is "zh-TR" or "zh-Hant")
        {
            var alias = row.TargetAbbreviation == "zh-TR" ? "zh-Hant" : "zh-TR";
            language = available.FirstOrDefault(l => l.Abbreviation == alias);
        }

        language ??= available.FirstOrDefault(l =>
            string.Equals(l.EnglishName, row.TargetLanguage, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(l.ChineseName, row.TargetLanguage, StringComparison.OrdinalIgnoreCase));

        if (language is not null)
        {
            SelectedLanguage = language;
        }
        else
        {
            ResultMeta = $"目标：{row.TargetLanguage}（当前模型不支持）";
        }
    }

    [RelayCommand]
    private void CopyResult()
    {
        if (string.IsNullOrWhiteSpace(ResultText))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(ResultText);
            _notifications.Success("已复制译文");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _notifications.Warning("剪贴板被占用", "请稍后重试");
        }
    }

    [RelayCommand]
    private void UseResultAsSource()
    {
        if (string.IsNullOrWhiteSpace(ResultText))
        {
            return;
        }

        // This action only copies the current output; it is not a new
        // translation, so keep the existing result until translation starts.
        SourceText = ResultText;
    }

    [RelayCommand]
    private void DeleteHistory(TranslationHistoryRow? row)
    {
        if (row is null)
        {
            return;
        }

        History.Remove(row);
        OnPropertyChanged(nameof(HasHistory));
    }

    [RelayCommand]
    private void ClearHistory()
    {
        History.Clear();
        OnPropertyChanged(nameof(HasHistory));
    }

}
