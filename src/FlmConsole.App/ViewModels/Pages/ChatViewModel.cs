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

    /// <summary>Secondary state shown under the bubble (stopped, generation failed).</summary>
    [ObservableProperty]
    private string _marker = string.Empty;

    /// <summary>True when the bubble holds an error placeholder instead of model output.</summary>
    [ObservableProperty]
    private bool _isError;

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
    private readonly IFlmServerHost _serverHost;
    private readonly INotificationService _notifications;
    private readonly ILogger<ChatViewModel> _logger;
    private CancellationTokenSource? _generationCts;

    public ChatViewModel(
        IFlmServerClient client,
        IModelCatalog catalog,
        IFlmServerHost serverHost,
        INotificationService notifications,
        ILogger<ChatViewModel> logger)
    {
        _client = client;
        _catalog = catalog;
        _serverHost = serverHost;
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

    public bool ShowSingleTurnBadge => HasChatModels && SelectedModel?.IsSingleTurn == true;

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
            // Translation models have their own page and reject chat history.
            .Where(m => !m.IsTranslation)
            .ToList();

        var previous = SelectedModel?.Tag;
        ChatModels.Clear();
        foreach (var model in models)
        {
            ChatModels.Add(model);
        }

        HasChatModels = ChatModels.Count > 0;
        OnPropertyChanged(nameof(ShowSingleTurnBadge));
        SelectedModel = ChatModels.FirstOrDefault(m => m.Tag == previous) ?? ChatModels.FirstOrDefault();
        UpdateThinkingSupport();
        UpdateCanSend();

        // An empty picker is confusing; explain what is missing instead.
        ModelHint = ChatModels.Count == 0
            ? "没有已安装的对话模型。请先在「模型库」下载一个 LLM。"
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

    partial void OnSelectedModelChanged(FlmModel? value)
    {
        OnPropertyChanged(nameof(ShowSingleTurnBadge));
        UpdateThinkingSupport();
    }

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
            if (!await EnsureServerAsync(_generationCts.Token).ConfigureAwait(true))
            {
                reply.Text = "无法连接服务：启动或切换模型失败，详情见「服务与 API」的日志。";
                reply.IsError = true;
                return;
            }

            // Measure TTFT/tok·s from the request, not from any server restart.
            stopwatch.Restart();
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
                        if (chunk.PromptTokens is { } prompt)
                        {
                            var contextLimit = SelectedModel?.ContextLength ?? 0;
                            ContextUsage = contextLimit > 0
                                ? $"上下文 {prompt} / {contextLimit}"
                                : $"上下文 {prompt}";
                        }

                        break;

                    case ChatChunkKind.Error:
                    {
                        var detail = chunk.Text is { Length: > 0 } errorText ? errorText : "未知错误";
                        if (content.Length == 0 && reply.Text.Length == 0)
                        {
                            reply.Text = $"（生成失败：{detail}）";
                            reply.IsError = true;
                        }
                        else
                        {
                            reply.Marker = "生成失败";
                        }

                        _notifications.Error("生成失败", detail);
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            reply.Marker = "已停止";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Chat request failed");
            _notifications.Error("请求失败", ex.Message);
            if (string.IsNullOrEmpty(reply.Text))
            {
                reply.Text = $"请求失败：{ex.Message}";
                reply.IsError = true;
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

    /// <summary>
    /// Chat shares FLM's single LLM slot with translation: a running server
    /// with the selected model is reused, while any other LLM makes
    /// <c>flm serve</c> restart, keeping the ASR/embedding/decision sidecars
    /// and the port.
    /// </summary>
    private async Task<bool> EnsureServerAsync(CancellationToken cancellationToken)
    {
        if (SelectedModel is not { } model)
        {
            return false;
        }

        if (_serverHost.State == ServerState.Starting)
        {
            if (!await WaitForServerAsync(cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        else if (_serverHost.State == ServerState.Stopping)
        {
            // Let the in-flight stop finish before deciding whether to start.
            await WaitForStopToFinishAsync(cancellationToken).ConfigureAwait(true);
        }

        if (_serverHost.State == ServerState.Running)
        {
            // Another LLM may have started while we were waiting; reuse it only
            // when it is the model the user selected.
            if (string.Equals(_serverHost.CurrentSettings?.ChatModel, model.Tag, StringComparison.OrdinalIgnoreCase))
            {
                ServerReady = true;
                return true;
            }
        }

        var running = _serverHost.CurrentSettings;
        var settings = (running ?? new ServeSettings()) with
        {
            ChatModel = model.Tag,
            Port = running?.Port ?? _client.Options.Port,
            Host = running?.Host ?? _client.Options.Host,
        };

        try
        {
            var started = await _serverHost.StartAsync(settings, cancellationToken).ConfigureAwait(true);
            if (!started)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                _notifications.Error("服务启动失败", "详情见「服务与 API」的日志");
                return false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not start the server for chat");
            _notifications.Error("服务启动失败", ex.Message);
            return false;
        }

        ServerReady = true;
        return true;
    }

    private async Task<bool> WaitForServerAsync(CancellationToken cancellationToken)
    {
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
            // Subscribe first, then re-check: a transition between the caller's
            // check and the subscription must not be missed.
            var state = _serverHost.State;
            if (state == ServerState.Running)
            {
                ServerReady = true;
                return true;
            }

            if (state is ServerState.Stopped or ServerState.Failed)
            {
                _notifications.Error("服务启动失败", "详情见「服务与 API」的日志");
                return false;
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

    private async Task WaitForStopToFinishAsync(CancellationToken cancellationToken)
    {
        if (_serverHost.State != ServerState.Stopping)
        {
            return;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnStateChanged(object? sender, ServerState state)
        {
            if (state is not (ServerState.Starting or ServerState.Stopping))
            {
                completion.TrySetResult(true);
            }
        }

        _serverHost.StateChanged += OnStateChanged;
        try
        {
            if (_serverHost.State != ServerState.Stopping)
            {
                return;
            }

            try
            {
                await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
                    .ConfigureAwait(true);
            }
            catch (TimeoutException)
            {
                // Fall through: the subsequent StartAsync reports the real error.
            }
        }
        finally
        {
            _serverHost.StateChanged -= OnStateChanged;
        }
    }

    private ChatRequest BuildRequest(string text)
    {
        var model = SelectedModel!;
        // A single-turn model rejects any request carrying an assistant
        // message, so send only the message the user just submitted.
        List<ChatMessage> history = model.IsSingleTurn
            ? new List<ChatMessage>
            {
                new() { Role = "user", Content = text },
            }
            : TrimHistoryToFit(
                Messages
                    .Where(m => !m.IsStreaming && !m.IsError && !string.IsNullOrEmpty(m.Text))
                    .Select(m => new ChatMessage
                    {
                        Role = m.IsUser ? "user" : "assistant",
                        Content = m.Text,
                    })
                    .ToList(),
                model.ContextLength,
                Parameters.MaxTokens);

        return new ChatRequest
        {
            Model = model.Tag,
            Messages = history,
            Stream = true,
            StreamOptions = new ChatStreamOptions { IncludeUsage = true },
            Temperature = Parameters.Temperature,
            TopP = Parameters.TopP,
            TopK = Parameters.TopK,
            MaxTokens = Parameters.MaxTokens > 0 ? Parameters.MaxTokens : null,
            PresencePenalty = Parameters.PresencePenalty != 0 ? Parameters.PresencePenalty : null,
            FrequencyPenalty = Parameters.FrequencyPenalty != 0 ? Parameters.FrequencyPenalty : null,
            RepetitionPenalty = Math.Abs(Parameters.RepetitionPenalty - 1.0) > 0.001 ? Parameters.RepetitionPenalty : null,
            Seed = Parameters.Seed,
            ReasoningEffort = string.IsNullOrEmpty(Parameters.ReasoningEffort) ? null : Parameters.ReasoningEffort,
            Think = SupportsThinking ? ThinkingEnabled : null,
        };
    }

    /// <summary>
    /// Keeps the most recent turns within a conservative character budget for
    /// the model's context window so a long session is not rejected by the
    /// server. The newest message (the current user input) is always kept.
    /// </summary>
    private static List<ChatMessage> TrimHistoryToFit(List<ChatMessage> history, int contextLength, int maxTokens)
    {
        if (history.Count == 0 || contextLength <= 0)
        {
            return history;
        }

        var reservedTokens = Math.Max(maxTokens > 0 ? maxTokens : 4096, 0) + 128;
        var availableTokens = Math.Max(0, contextLength - reservedTokens);
        var charBudget = availableTokens * 2;

        var kept = new List<ChatMessage>();
        var used = 0;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var message = history[i];
            var length = message.Content.Length;
            if (kept.Count > 0 && used + length > charBudget)
            {
                break;
            }

            kept.Add(message);
            used += length;
        }

        kept.Reverse();

        // Never begin the conversation with an orphan assistant turn.
        while (kept.Count > 0 && kept[0].Role != "user")
        {
            kept.RemoveAt(0);
        }

        return kept;
    }
}
