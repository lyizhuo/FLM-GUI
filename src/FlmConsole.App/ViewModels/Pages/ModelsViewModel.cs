using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlmConsole.App.Services;
using FlmConsole.Core.Catalog;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Hosting;
using FlmConsole.Core.Http;
using FlmConsole.Core.Server;
using FlmConsole.Core.Models;
using Microsoft.Extensions.Logging;

namespace FlmConsole.App.ViewModels.Pages;

/// <summary>
/// Which dimension the library is grouped by.
/// </summary>
public enum ModelGrouping
{
    ByKind,
    ByLab,
}

/// <summary>
/// One selectable filter chip.
/// </summary>
public sealed partial class FilterChip : ObservableObject
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public int? Count { get; set; }

    public string DisplayLabel => Count is { } count ? $"{Label} {count}" : Label;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>False for the labs/types that have no models right now.</summary>
    [ObservableProperty]
    private bool _isAvailable = true;

    /// <summary>Raises a change notification for <see cref="DisplayLabel"/>.</summary>
    public void NotifyDisplayChanged() => OnPropertyChanged(nameof(DisplayLabel));
}

/// <summary>
/// A model row with everything the card shows.
/// </summary>
public sealed partial class ModelCardViewModel : ObservableObject
{
    public ModelCardViewModel(FlmModel model)
    {
        Model = model;
    }

    public FlmModel Model { get; }

    public string Tag => Model.Tag;

    public string Name => Model.Name;

    public string KindLabel => Model.Kind switch
    {
        FlmModelKind.Llm => "LLM",
        FlmModelKind.Vlm => "VLM",
        FlmModelKind.Asr => "ASR",
        FlmModelKind.Embedding => "EMB",
        FlmModelKind.Decision => "D3",
        _ => "—",
    };

    public string MetaLine => $"{Model.Parameters} · {Model.SizeDisplay} · ctx {Model.ContextDisplay}";

    public IReadOnlyList<string> Capabilities
    {
        get
        {
            var caps = new List<string>();
            if (Model.Kind is FlmModelKind.Llm or FlmModelKind.Vlm)
            {
                caps.Add("对话");
            }

            if (Model.IsVision)
            {
                caps.Add("图像");
            }

            if (Model.IsSpeechRecognition)
            {
                caps.Add("音频");
            }

            if (Model.HasLabel("tool-calling"))
            {
                caps.Add("工具调用");
            }

            if (Model.Thinks)
            {
                caps.Add("推理");
            }

            if (Model.Kind == FlmModelKind.Embedding)
            {
                caps.Add("向量");
            }

            if (Model.Kind == FlmModelKind.Decision)
            {
                caps.Add("决策");
            }

            return caps;
        }
    }

    public bool ShowsStreamingBadge => Model.SupportsStreamingTranscription;

    /// <summary>True while this model is being pulled.</summary>
    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private double _downloadPercent;

    [ObservableProperty]
    private string? _downloadDetail;

    [ObservableProperty]
    private bool _isBusy;

    public bool IsInstalled => Model.IsInstalled;

    public string StatusLabel => IsDownloading
        ? "下载中"
        : IsBusy
            ? "处理中"
            : Model.IsInstalled
                ? "已安装"
                : "未安装";

    /// <summary>Freshly pulled models need a catalogue reload to flip to installed.</summary>
    [ObservableProperty]
    private bool _justInstalled;
}

/// <summary>
/// The model library: browse the catalogue, download, remove and load models.
/// </summary>
public sealed partial class ModelsViewModel : PageViewModel
{
    private readonly IModelCatalog _catalog;
    private readonly IModelDownloadService _downloads;
    private readonly IFlmServerClient _client;
    private readonly IFlmServerHost _serverHost;
    private readonly INotificationService _notifications;
    private readonly IModelPathService _modelPath;
    private readonly IAppSettingsStore _settingsStore;
    private readonly ILogger<ModelsViewModel> _logger;

    private IReadOnlyList<FlmModel> _allModels = [];
    private readonly Dictionary<string, ModelCardViewModel> _cardCache = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _searchDebounce;

    /// <summary>
    /// How many cards are appended per dispatcher turn. Realising a card's
    /// template costs a few milliseconds; 78 at once freezes the window for
    /// long enough to notice, while small batches keep it responsive.
    /// </summary>
    private const int CardBatchSize = 6;

    private int _filterGeneration;

    public ModelsViewModel(
        IModelCatalog catalog,
        IModelDownloadService downloads,
        IFlmServerClient client,
        IFlmServerHost serverHost,
        INotificationService notifications,
        IModelPathService modelPath,
        IAppSettingsStore settingsStore,
        ILogger<ModelsViewModel> logger)
    {
        _catalog = catalog;
        _client = client;
        _serverHost = serverHost;
        _downloads = downloads;
        _notifications = notifications;
        _modelPath = modelPath;
        _settingsStore = settingsStore;
        _logger = logger;

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _searchDebounce.Tick += async (_, _) =>
        {
            _searchDebounce.Stop();
            await ApplyFiltersAsync().ConfigureAwait(true);
        };

        InstallFilter = CreateInstallFilters();
        KindFilters = CreateKindFilters();
        LabFilters = [];
    }

    // ---------------------------------------------------------------- filters

    public ObservableCollection<FilterChip> InstallFilter { get; }

    public ObservableCollection<FilterChip> KindFilters { get; }

    public ObservableCollection<FilterChip> LabFilters { get; }

    [ObservableProperty]
    private string _selectedInstallFilter = "all";

    [ObservableProperty]
    private string _selectedKindFilter = "all";

    [ObservableProperty]
    private string _selectedLabFilter = "all";

    [ObservableProperty]
    private ModelGrouping _grouping = ModelGrouping.ByKind;

    public bool IsGroupedByKind => Grouping == ModelGrouping.ByKind;

    public bool IsGroupedByLab => Grouping == ModelGrouping.ByLab;

    [ObservableProperty]
    private string _searchText = string.Empty;

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    [ObservableProperty]
    private string _resultSummary = "—";

    /// <summary>True while cards are being appended in the background.</summary>
    [ObservableProperty]
    private bool _isLoadingCards;

    /// <summary>E.g. <c>正在载入 24/78…</c>; empty when everything is shown.</summary>
    [ObservableProperty]
    private string _loadingText = string.Empty;

    /// <summary>No model matched the current filters.</summary>
    [ObservableProperty]
    private bool _isEmpty;

    // ---------------------------------------------------------------- data

    public ObservableCollection<ModelCardViewModel> VisibleModels { get; } = [];

    /// <summary>Models currently being pulled, shown above the grid.</summary>
    public ObservableCollection<ModelCardViewModel> ActiveDownloads { get; } = [];

    [ObservableProperty]
    private bool _hasActiveDownloads;

    [ObservableProperty]
    private ModelCardViewModel? _selectedModel;

    [ObservableProperty]
    private bool _isDetailOpen;

    [ObservableProperty]
    private string _catalogPath = string.Empty;

    // ---------------------------------------------------------------- commands

    [RelayCommand]
    private async Task SelectInstallFilterAsync(FilterChip? chip)
    {
        if (chip is null)
        {
            return;
        }

        SelectedInstallFilter = chip.Key;
        foreach (var item in InstallFilter)
        {
            item.IsSelected = item.Key == chip.Key;
        }

        await ApplyFiltersAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SelectKindFilterAsync(FilterChip? chip)
    {
        if (chip is null)
        {
            return;
        }

        SelectedKindFilter = chip.Key;
        foreach (var item in KindFilters)
        {
            item.IsSelected = item.Key == chip.Key;
        }

        await ApplyFiltersAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SelectLabFilterAsync(FilterChip? chip)
    {
        if (chip is null)
        {
            return;
        }

        SelectedLabFilter = chip.Key;
        foreach (var item in LabFilters)
        {
            item.IsSelected = item.Key == chip.Key;
        }

        await ApplyFiltersAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SetGroupingAsync(string? grouping)
    {
        Grouping = grouping == "lab" ? ModelGrouping.ByLab : ModelGrouping.ByKind;
        OnPropertyChanged(nameof(IsGroupedByKind));
        OnPropertyChanged(nameof(IsGroupedByLab));
        await ApplyFiltersAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadCatalogAsync(force: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task DownloadAsync(ModelCardViewModel? card)
    {
        if (card is null || card.IsDownloading)
        {
            return;
        }

        card.IsDownloading = true;
        card.JustInstalled = false;
        ActiveDownloads.Add(card);
        HasActiveDownloads = true;

        try
        {
            var useModelScope = _settingsStore.Load().UseModelScope;
            var ok = await _downloads.DownloadAsync(card.Tag, useModelScope: useModelScope).ConfigureAwait(true);
            if (ok)
            {
                card.JustInstalled = true;
                _notifications.Success($"{card.Tag} 下载完成", "哈希校验通过，可以加载");
                await LoadCatalogAsync(force: true).ConfigureAwait(true);
            }
            else
            {
                _notifications.Error($"{card.Tag} 下载失败", "详情见日志");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Download failed for {Tag}", card.Tag);
            _notifications.Error($"{card.Tag} 下载失败", ex.Message);
        }
        finally
        {
            card.IsDownloading = false;
            ActiveDownloads.Remove(card);
            HasActiveDownloads = ActiveDownloads.Count > 0;
        }
    }

    [RelayCommand]
    private void CancelDownload(ModelCardViewModel? card)
    {
        if (card is not null)
        {
            _downloads.Cancel(card.Tag);
        }
    }

    /// <summary>
    /// Loads an installed model into a running server. Without a server this
    /// explains what to do instead of silently doing nothing.
    /// </summary>
    [RelayCommand]
    private async Task LoadAsync(ModelCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        if (_serverHost.State != ServerState.Running)
        {
            _notifications.Warning("服务未运行", "请先在「总览」或「服务与 API」启动服务，再加载模型");
            return;
        }

        card.IsBusy = true;
        try
        {
            // A chat request naming the model makes the server load it.
            var result = await _client.CompleteChatAsync(new ChatRequest
            {
                Model = card.Tag,
                Messages = [new ChatMessage { Role = "user", Content = "hi" }],
                Stream = false,
            }).ConfigureAwait(true);

            if (result.Success)
            {
                _notifications.Success($"已加载 {card.Tag}", "模型已驻留到 NPU");
            }
            else
            {
                _notifications.Error($"加载 {card.Tag} 失败", result.Content);
            }
        }
        finally
        {
            card.IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(ModelCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        card.IsBusy = true;
        try
        {
            await _downloads.RemoveAsync(card.Tag).ConfigureAwait(true);
            _notifications.Success($"已删除 {card.Tag}");
            await LoadCatalogAsync(force: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _notifications.Error($"删除 {card.Tag} 失败", ex.Message);
        }
        finally
        {
            card.IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task VerifyAsync(ModelCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        card.IsBusy = true;
        _notifications.Info($"正在校验 {card.Tag}", "逐文件比对哈希…");
        try
        {
            var ok = await _downloads.CheckAsync(card.Tag).ConfigureAwait(true);
            if (ok)
            {
                _notifications.Success($"{card.Tag} 校验通过");
            }
            else
            {
                _notifications.Warning($"{card.Tag} 校验未通过", "可以尝试强制重新下载");
            }
        }
        finally
        {
            card.IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EstimateAsync(ModelCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        card.IsBusy = true;
        try
        {
            var bytes = await _downloads.EstimateAsync(card.Tag).ConfigureAwait(true);
            if (bytes is { } size)
            {
                _notifications.Info($"{card.Tag} 需要 {size / 1_000_000_000d:0.0} GB", "flm pull --dry-run");
            }
            else
            {
                _notifications.Warning($"{card.Tag} 无法预估体积", "服务端未返回总量");
            }
        }
        finally
        {
            card.IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenDetail(ModelCardViewModel? card)
    {
        SelectedModel = card;
        IsDetailOpen = card is not null;
    }

    [RelayCommand]
    private void CloseDetail()
    {
        IsDetailOpen = false;
        SelectedModel = null;
    }

    // ---------------------------------------------------------------- loading

    protected override Task OnFirstActivateAsync(CancellationToken cancellationToken) =>
        LoadCatalogAsync(force: false, cancellationToken);

    protected override Task OnReactivateAsync(CancellationToken cancellationToken) =>
        Task.CompletedTask; // the catalogue only changes when we pull or remove

    private async Task LoadCatalogAsync(bool force, CancellationToken cancellationToken = default)
    {
        if (IsLoading)
        {
            return;
        }

        // The shared catalogue is usually warm already (the overview loads it
        // at startup); only show the full-page loader when flm list will really
        // run, not for a cached read that returns immediately.
        IsLoading = force || _catalog.LoadedAt is null;
        var loaded = false;
        try
        {
            // The shared catalogue is already loaded after the first visit, so
            // reopening this page does not spawn a process; only the refresh
            // button forces a re-read.
            _allModels = await _catalog.GetAsync(forceReload: force, cancellationToken: cancellationToken)
                .ConfigureAwait(true);

            CatalogPath = _modelPath.CurrentPath;
            BuildFilters();
            loaded = true;
        }
        catch (OperationCanceledException)
        {
            // Navigating away mid-load is normal.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Catalog load failed");
            _notifications.Error("读取模型目录失败", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }

        if (loaded)
        {
            // Drop the full-page loader before appending cards, so the grid
            // becomes visible and grows in batches instead of freezing.
            await ApplyFiltersAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private void BuildFilters()
    {
        KindFilters.Clear();
        foreach (var chip in CreateKindFilters())
        {
            KindFilters.Add(chip);
        }

        var kindCounts = _allModels.GroupBy(m => m.Kind).ToDictionary(g => g.Key, g => g.Count());
        foreach (var chip in KindFilters)
        {
            chip.Count = chip.Key == "all"
                ? _allModels.Count
                : chip.Key switch
                {
                    "llm" => kindCounts.GetValueOrDefault(FlmModelKind.Llm),
                    "vlm" => kindCounts.GetValueOrDefault(FlmModelKind.Vlm),
                    "asr" => kindCounts.GetValueOrDefault(FlmModelKind.Asr),
                    "embed" => kindCounts.GetValueOrDefault(FlmModelKind.Embedding),
                    "decision" => kindCounts.GetValueOrDefault(FlmModelKind.Decision),
                    _ => 0,
                };
            chip.IsAvailable = chip.Key == "all" || chip.Count > 0;
            chip.IsSelected = chip.Key == SelectedKindFilter;
            chip.NotifyDisplayChanged();
        }

        LabFilters.Clear();
        var labGroups = _allModels
            .GroupBy(m => m.Lab)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        var allChip = new FilterChip { Key = "all", Label = "全部厂商", Count = _allModels.Count, IsSelected = SelectedLabFilter == "all" };
        LabFilters.Add(allChip);

        foreach (var group in labGroups)
        {
            LabFilters.Add(new FilterChip
            {
                Key = group.Key,
                Label = group.Key,
                Count = group.Count(),
                IsSelected = SelectedLabFilter == group.Key,
            });
        }

        foreach (var chip in LabFilters)
        {
            chip.NotifyDisplayChanged();
        }

        var installedCount = _allModels.Count(m => m.IsInstalled);
        foreach (var chip in InstallFilter)
        {
            chip.Count = chip.Key switch
            {
                "installed" => installedCount,
                "not-installed" => _allModels.Count - installedCount,
                _ => _allModels.Count,
            };
            chip.IsSelected = chip.Key == SelectedInstallFilter;
            chip.NotifyDisplayChanged();
        }
    }

    private async Task ApplyFiltersAsync(CancellationToken cancellationToken = default)
    {
        var generation = ++_filterGeneration;

        IEnumerable<FlmModel> query = _allModels;

        query = SelectedInstallFilter switch
        {
            "installed" => query.Where(m => m.IsInstalled),
            "not-installed" => query.Where(m => !m.IsInstalled),
            _ => query,
        };

        if (Grouping == ModelGrouping.ByKind && SelectedKindFilter != "all")
        {
            query = SelectedKindFilter switch
            {
                "llm" => query.Where(m => m.Kind == FlmModelKind.Llm),
                "vlm" => query.Where(m => m.Kind == FlmModelKind.Vlm),
                "asr" => query.Where(m => m.Kind == FlmModelKind.Asr),
                "embed" => query.Where(m => m.Kind == FlmModelKind.Embedding),
                "decision" => query.Where(m => m.Kind == FlmModelKind.Decision),
                _ => query,
            };
        }

        if (Grouping == ModelGrouping.ByLab && SelectedLabFilter != "all")
        {
            query = query.Where(m => m.Lab == SelectedLabFilter);
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var term = SearchText.Trim();
            query = query.Where(m =>
                m.Tag.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.Family.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.Lab.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                m.Labels.Any(l => l.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        var results = query.ToList();

        VisibleModels.Clear();
        ResultSummary = $"{results.Count} 个模型";
        IsEmpty = results.Count == 0;
        IsLoadingCards = results.Count > 0;
        LoadingText = results.Count > 0 ? $"正在载入 0/{results.Count}…" : string.Empty;

        if (results.Count == 0)
        {
            return;
        }

        // Give the empty grid one frame to show its loading state before the
        // first card templates are realised.
        await YieldToRenderAsync(cancellationToken).ConfigureAwait(true);

        for (var start = 0; start < results.Count; start += CardBatchSize)
        {
            if (generation != _filterGeneration)
            {
                return;
            }

            var end = Math.Min(start + CardBatchSize, results.Count);
            for (var index = start; index < end; index++)
            {
                VisibleModels.Add(GetOrCreateCard(results[index]));
            }

            if (generation != _filterGeneration)
            {
                return;
            }

            LoadingText = $"正在载入 {VisibleModels.Count}/{results.Count}…";

            if (VisibleModels.Count < results.Count)
            {
                await YieldToRenderAsync(cancellationToken).ConfigureAwait(true);
            }
        }

        if (generation == _filterGeneration)
        {
            IsLoadingCards = false;
            LoadingText = string.Empty;
        }
    }

    /// <summary>
    /// Lets WPF render and process input between card batches. A plain
    /// <c>Task.Delay</c> continuation runs at Normal priority, ahead of Render,
    /// so the window can stay frozen through every batch even though the task
    /// looked asynchronous. Off the UI thread (unit tests) it falls back to a
    /// timer because no dispatcher is pumping.
    /// </summary>
    private static async Task YieldToRenderAsync(CancellationToken cancellationToken)
    {
        if (System.Windows.Application.Current is { } application
            && application.Dispatcher.CheckAccess())
        {
            await application.Dispatcher.InvokeAsync(
                static () => { },
                System.Windows.Threading.DispatcherPriority.Background);
            return;
        }

        await Task.Delay(1, cancellationToken).ConfigureAwait(true);
    }

    private ModelCardViewModel GetOrCreateCard(FlmModel model)
    {
        // Reuse the card view model across filter changes so its download
        // progress and busy state survive a search or a chip click.
        if (_cardCache.TryGetValue(model.Tag, out var card) && card.Model == model)
        {
            return card;
        }

        card = new ModelCardViewModel(model);
        _cardCache[model.Tag] = card;
        return card;
    }

    /// <summary>Applies a pull progress update from the download service.</summary>
    public void ApplyDownloadProgress(DownloadProgress progress)
    {
        var card = ActiveDownloads.FirstOrDefault(c => c.Tag.Equals(progress.Tag, StringComparison.OrdinalIgnoreCase))
                   ?? VisibleModels.FirstOrDefault(c => c.Tag.Equals(progress.Tag, StringComparison.OrdinalIgnoreCase));

        if (card is null)
        {
            return;
        }

        if (progress.Percent is { } percent)
        {
            card.DownloadPercent = percent;
        }

        card.DownloadDetail = progress.State switch
        {
            DownloadState.Downloading when progress.BytesTotal is { } total =>
                $"{progress.BytesDownloaded / 1_000_000d:0} / {total / 1_000_000d:0} MB",
            DownloadState.Verifying => "校验中…",
            DownloadState.Completed => "已完成",
            DownloadState.Failed => "失败",
            DownloadState.Cancelled => "已取消",
            _ => progress.Message,
        };
    }

    private static ObservableCollection<FilterChip> CreateInstallFilters() =>
    [
        new() { Key = "all", Label = "全部", IsSelected = true },
        new() { Key = "installed", Label = "已安装" },
        new() { Key = "not-installed", Label = "未安装" },
    ];

    private static ObservableCollection<FilterChip> CreateKindFilters() =>
    [
        new() { Key = "all", Label = "全部类型", IsSelected = true },
        new() { Key = "llm", Label = "LLM" },
        new() { Key = "vlm", Label = "视觉 VLM" },
        new() { Key = "asr", Label = "语音 ASR" },
        new() { Key = "embed", Label = "向量" },
        new() { Key = "decision", Label = "决策" },
    ];
}
