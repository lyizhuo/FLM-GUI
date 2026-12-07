using System.Collections.ObjectModel;
using System.Diagnostics;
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
/// A chat bubble.
/// </summary>
public sealed partial class ChatMessageViewModel : ObservableObject
{
    public required bool IsUser { get; init; }

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string _reasoning = string.Empty;

    [ObservableProperty]
    private bool _hasReasoning;

    /// <summary>Timing and token counts, shown under the reply.</summary>
    [ObservableProperty]
    private string _stats = string.Empty;

    [ObservableProperty]
    private bool _isStreaming;

    public string Avatar => IsUser ? "你" : "AI";
}

/// <summary>
/// The sampling controls exposed in the parameters popover. Values match what
/// FLM reads from a <c>/v1/chat/completions</c> request.
/// </summary>
public sealed partial class SamplingParameters : ObservableObject
{
    [ObservableProperty]
    private double _temperature = 0.7;

    [ObservableProperty]
    private double _topP = 0.95;

    [ObservableProperty]
    private int _topK = 40;

    [ObservableProperty]
    private double _minP;

    [ObservableProperty]
    private int _maxTokens = 4096;

    [ObservableProperty]
    private double _presencePenalty;

    [ObservableProperty]
    private double _frequencyPenalty;

    [ObservableProperty]
    private double _repetitionPenalty = 1.0;

    [ObservableProperty]
    private int? _seed;

    [ObservableProperty]
    private string _reasoningEffort = string.Empty;

    /// <summary>Number of settings that differ from the defaults.</summary>
    public int ChangedCount
    {
        get
        {
            var count = 0;
            if (Math.Abs(Temperature - 0.7) > 0.001) count++;
            if (Math.Abs(TopP - 0.95) > 0.001) count++;
            if (TopK != 40) count++;
            if (Math.Abs(MinP) > 0.001) count++;
            if (MaxTokens != 4096) count++;
            if (Math.Abs(PresencePenalty) > 0.001) count++;
            if (Math.Abs(FrequencyPenalty) > 0.001) count++;
            if (Math.Abs(RepetitionPenalty - 1.0) > 0.001) count++;
            if (Seed is not null) count++;
            if (!string.IsNullOrEmpty(ReasoningEffort)) count++;
            return count;
        }
    }

    public string BadgeText => ChangedCount == 0 ? "默认" : $"{ChangedCount} 项修改";

    public void Reset()
    {
        Temperature = 0.7;
        TopP = 0.95;
        TopK = 40;
        MinP = 0;
        MaxTokens = 4096;
        PresencePenalty = 0;
        FrequencyPenalty = 0;
        RepetitionPenalty = 1.0;
        Seed = null;
        ReasoningEffort = string.Empty;
        NotifyBadge();
    }

    public void NotifyBadge()
    {
        OnPropertyChanged(nameof(ChangedCount));
        OnPropertyChanged(nameof(BadgeText));
    }

    partial void OnTemperatureChanged(double value) => NotifyBadge();
    partial void OnTopPChanged(double value) => NotifyBadge();
    partial void OnTopKChanged(int value) => NotifyBadge();
    partial void OnMinPChanged(double value) => NotifyBadge();
    partial void OnMaxTokensChanged(int value) => NotifyBadge();
    partial void OnPresencePenaltyChanged(double value) => NotifyBadge();
    partial void OnFrequencyPenaltyChanged(double value) => NotifyBadge();
    partial void OnRepetitionPenaltyChanged(double value) => NotifyBadge();
    partial void OnSeedChanged(int? value) => NotifyBadge();
    partial void OnReasoningEffortChanged(string value) => NotifyBadge();
}

/// <summary>
/// Chat against the running server, with streaming and sampling controls.
/// </summary>
public sealed partial class ChatViewModel : PageViewModel
{
    private readonly IFlmServerClient _client;
    private readonly IModelCatalog _catalog;
    private readonly INotificationService _notifications;
    private readonly ILogger<ChatViewModel> _logger;
    private CancellationTokenSource? _generationCts;

    public ChatViewModel(
        IFlmServerClient client,
        IModelCatalog catalog,
        INotificationService notifications,
        ILogger<ChatViewModel> logger)
    {
        _client = client;
        _catalog = catalog;
        _notifications = notifications;
        _logger = logger;
        Parameters = new SamplingParameters();
    }

    public SamplingParameters Parameters { get; }

    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];

    public ObservableCollection<FlmModel> ChatModels { get; } = [];

    [ObservableProperty]
    private FlmModel? _selectedModel;

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private bool _isGenerating;

    [ObservableProperty]
    private bool _isParametersOpen;

    [ObservableProperty]
    private bool _canSend;

    [ObservableProperty]
    private string _contextUsage = "—";

    [ObservableProperty]
    private bool _serverReady;

    [ObservableProperty]
    private bool _supportsThinking;

    [ObservableProperty]
    private bool _thinkingEnabled = true;

    public bool HasMessages => Messages.Count > 0;

    // ---------------------------------------------------------------- lifecycle

    protected override async Task OnFirstActivateAsync(CancellationToken cancellationToken)
    {
        await LoadModelsAsync(cancellationToken).ConfigureAwait(true);
    }

    protected override async Task OnReactivateAsync(CancellationToken cancellationToken)
    {
        // Refresh from the cached catalogue: the user may have downloaded a
        // model since the first visit. This does not spawn flm list again.
        await LoadModelsAsync(cancellationToken).ConfigureAwait(true);
        UpdateCanSend();
    }

    /// <summary>Called by the shell when the server starts or stops.</summary>
    public void SyncServerState(ServerState state)
    {
        ServerReady = state == ServerState.Running;
        UpdateCanSend();
    }

    private async Task LoadModelsAsync(CancellationToken cancellationToken)
    {
        var models = (await _catalog.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(true))
            .Where(m => m.IsInstalled && m.Kind is FlmModelKind.Llm or FlmModelKind.Vlm)
            .ToList();

        var previous = SelectedModel?.Tag;
        ChatModels.Clear();
        foreach (var model in models)
        {
            ChatModels.Add(model);
        }

        HasChatModels = ChatModels.Count > 0;
        SelectedModel = ChatModels.FirstOrDefault(m => m.Tag == previous) ?? ChatModels.FirstOrDefault();
        UpdateThinkingSupport();
        UpdateCanSend();

        // An empty picker is confusing; explain what is missing instead.
        ModelHint = ChatModels.Count == 0
            ? "没有已安装的对话模型。请先在「模型库」下载一个 LLM 并启动服务。"
            : string.Empty;
    }

    /// <summary>Explains why the model picker may be empty.</summary>
    [ObservableProperty]
    private string _modelHint = string.Empty;

    /// <summary>True when the picker has at least one installed chat model.</summary>
    [ObservableProperty]
    private bool _hasChatModels;

    /// <summary>
    /// Drops text into the composer, used by “发送到对话” on the transcription
    /// page.
    /// </summary>
    public void SetDraft(string text)
    {
        Input = text;
        UpdateCanSend();
    }

    partial void OnSelectedModelChanged(FlmModel? value) => UpdateThinkingSupport();

    partial void OnThinkingEnabledChanged(bool value) => UpdateCanSend();

    partial void OnInputChanged(string value) => UpdateCanSend();

    private void UpdateThinkingSupport()
    {
        SupportsThinking = SelectedModel is { Thinks: true } || (SelectedModel?.HasLabel("reasoning") ?? false);
        if (!SupportsThinking)
        {
            ThinkingEnabled = false;
        }
    }

    private void UpdateCanSend() =>
        CanSend = !IsGenerating
                  && ServerReady
                  && SelectedModel is not null
                  && !string.IsNullOrWhiteSpace(Input);

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private void ToggleParameters() => IsParametersOpen = !IsParametersOpen;

    [RelayCommand]
    private void CloseParameters() => IsParametersOpen = false;

    [RelayCommand]
    private void ApplyParameters()
    {
        Parameters.NotifyBadge();
        IsParametersOpen = false;
        _notifications.Success("采样参数已应用",
            Parameters.ChangedCount == 0 ? "全部为默认值" : $"下次请求携带 {Parameters.ChangedCount} 项自定义参数");
    }

    [RelayCommand]
    private void ResetParameters()
    {
        Parameters.Reset();
        _notifications.Info("已恢复默认参数");
    }

    [RelayCommand]
    private void ClearConversation()
    {
        _generationCts?.Cancel();
        Messages.Clear();
        OnPropertyChanged(nameof(HasMessages));
        ContextUsage = "—";
        _notifications.Info("对话已清空");
    }

    [RelayCommand]
    private async Task SendAsync()
    {
        if (!CanSend || SelectedModel is null)
        {
            return;
        }

        var text = Input.Trim();
        Input = string.Empty;

        Messages.Add(new ChatMessageViewModel { IsUser = true, Text = text });
        OnPropertyChanged(nameof(HasMessages));

        var reply = new ChatMessageViewModel { IsUser = false, IsStreaming = true };
        Messages.Add(reply);

        IsGenerating = true;
        UpdateCanSend();

        _generationCts = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        TimeSpan? firstToken = null;

        try
        {
            var request = BuildRequest(text);
            var thinking = new System.Text.StringBuilder();
            var content = new System.Text.StringBuilder();

            await foreach (var chunk in _client.StreamChatAsync(request, _generationCts.Token).ConfigureAwait(true))
            {
                switch (chunk.Kind)
                {
                    case ChatChunkKind.Reasoning when chunk.Text is { } reasoning:
                        firstToken ??= stopwatch.Elapsed;
                        thinking.Append(reasoning);
                        reply.Reasoning = thinking.ToString();
                        reply.HasReasoning = true;
                        break;

                    case ChatChunkKind.Text when chunk.Text is { } delta:
                        firstToken ??= stopwatch.Elapsed;
                        content.Append(delta);
                        reply.Text = content.ToString();
                        break;

                    case ChatChunkKind.Usage:
                        var elapsed = stopwatch.Elapsed.TotalSeconds;
                        var completion = chunk.CompletionTokens ?? 0;
                        var rate = elapsed > 0 && completion > 0 ? completion / elapsed : 0;
                        reply.Stats = $"TTFT {firstToken?.TotalSeconds ?? 0:0.00}s · " +
                                      $"{completion} tokens · {rate:0.0} tok/s · 输入 {chunk.PromptTokens ?? 0}";
                        ContextUsage = chunk.PromptTokens is { } prompt
                            ? $"上下文 {prompt} / {SelectedModel?.ContextLength ?? 0}"
                            : ContextUsage;
                        break;

                    case ChatChunkKind.Error:
                        reply.Text = content.Length > 0 ? content.ToString() : string.Empty;
                        _notifications.Error("生成失败", chunk.Text);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            reply.Text += "\n（已停止）";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Chat request failed");
            _notifications.Error("请求失败", ex.Message);
            if (string.IsNullOrEmpty(reply.Text))
            {
                reply.Text = $"请求失败：{ex.Message}";
            }
        }
        finally
        {
            reply.IsStreaming = false;
            IsGenerating = false;
            _generationCts?.Dispose();
            _generationCts = null;
            UpdateCanSend();
        }
    }

    [RelayCommand]
    private void StopGeneration() => _generationCts?.Cancel();

    private ChatRequest BuildRequest(string text)
    {
        var model = SelectedModel!;
        var history = Messages
            .Where(m => !m.IsStreaming && !string.IsNullOrEmpty(m.Text))
            .Select(m => new ChatMessage
            {
                Role = m.IsUser ? "user" : "assistant",
                Content = m.Text,
            })
            .ToList();

        // The reply being generated has no text yet; history already covers the turn.
        if (history.Count == 0 || history[^1].Role == "user")
        {
            // the user message was just added above
        }

        return new ChatRequest
        {
            Model = model.Tag,
            Messages = history,
            Stream = true,
            StreamOptions = new ChatStreamOptions { IncludeUsage = true },
            Temperature = Parameters.Temperature,
            TopP = Parameters.TopP,
            TopK = Parameters.TopK,
            MinP = Parameters.MinP > 0 ? Parameters.MinP : null,
            MaxTokens = Parameters.MaxTokens > 0 ? Parameters.MaxTokens : null,
            PresencePenalty = Parameters.PresencePenalty != 0 ? Parameters.PresencePenalty : null,
            FrequencyPenalty = Parameters.FrequencyPenalty != 0 ? Parameters.FrequencyPenalty : null,
            RepetitionPenalty = Math.Abs(Parameters.RepetitionPenalty - 1.0) > 0.001 ? Parameters.RepetitionPenalty : null,
            Seed = Parameters.Seed,
            ReasoningEffort = string.IsNullOrEmpty(Parameters.ReasoningEffort) ? null : Parameters.ReasoningEffort,
            Think = SupportsThinking ? ThinkingEnabled : null,
        };
    }
}
