using System.Net.Http;
using System.Runtime.CompilerServices;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Http;
using FlmConsole.Core.Models;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

public class TranslationViewModelTests
{
    [Fact]
    public async Task TranslateRequest_UsesFixedSystemPromptAndOnlyCurrentText()
    {
        var client = new RecordingClient();
        var vm = CreateViewModel(client, TranslationModel());

        await vm.ActivateAsync();
        Assert.NotNull(vm.SelectedModel);

        vm.SourceText = "你好";
        Assert.True(vm.CanTranslate);

        vm.Parameters.Temperature = 0.42;
        vm.Parameters.TopP = 0.5;
        vm.Parameters.TopK = 7;
        vm.Parameters.RepetitionPenalty = 1.2;
        vm.Parameters.MaxTokensText = "256";
        vm.Parameters.SeedText = "42";

        await vm.TranslateCommand.ExecuteAsync(null);

        var request = Assert.Single(client.Requests);
        Assert.Equal("hy-mt3-flash:1.8b", request.Model);
        Assert.Equal(2, request.Messages.Count);
        Assert.Equal("system", request.Messages[0].Role);
        Assert.Equal(
            "Translate the following text into English. Note that you should only output " +
            "the translated result without any additional explanation.",
            request.Messages[0].Content);
        Assert.Equal("user", request.Messages[1].Role);
        Assert.Equal("你好", request.Messages[1].Content);
        Assert.Equal(0.42, request.Temperature);
        Assert.Equal(0.5, request.TopP);
        Assert.Equal(7, request.TopK);
        Assert.Equal(1.2, request.RepetitionPenalty);
        Assert.Equal(256, request.MaxTokens);
        Assert.Equal(42, request.Seed);

        Assert.Equal("译文一", vm.ResultText);
        Assert.True(vm.HasResult);
        Assert.Single(vm.History);
        Assert.NotEmpty(vm.History[0].SourcePreview);
        Assert.NotEmpty(vm.History[0].ResultPreview);
    }

    [Fact]
    public async Task History_DeletesOneRowOnly()
    {
        var client = new RecordingClient();
        var vm = CreateViewModel(client, TranslationModel());
        await vm.ActivateAsync();

        vm.SourceText = "a";
        await vm.TranslateCommand.ExecuteAsync(null);
        vm.SourceText = "b";
        await vm.TranslateCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.History.Count);
        var first = vm.History[0];
        var second = vm.History[1];

        vm.DeleteHistoryCommand.Execute(first);

        Assert.Single(vm.History);
        Assert.Same(second, vm.History[0]);
        Assert.True(vm.HasHistory);

        vm.ClearHistoryCommand.Execute(null);
        Assert.Empty(vm.History);
        Assert.False(vm.HasHistory);
    }

    [Fact]
    public async Task ModelChange_NarrowsHyMt2Targets()
    {
        var catalog = new StubCatalog(
        [
            TranslationModel("hy-mt3-flash:1.8b", "hy-mt3"),
            TranslationModel("hy-mt2-flash:1.8b", "hy-mt2"),
        ]);
        var vm = CreateViewModel(new RecordingClient(), catalog);

        await vm.ActivateAsync();
        Assert.Equal(102, vm.Languages.Count);

        vm.SelectedModel = vm.TranslationModels.Single(m => m.Tag.StartsWith("hy-mt2"));
        Assert.Equal(38, vm.Languages.Count);
    }

    [Fact]
    public async Task LanguageSearch_FiltersWithoutChangingTarget()
    {
        var vm = CreateViewModel(new RecordingClient(), TranslationModel());
        await vm.ActivateAsync();
        var target = vm.SelectedLanguage;
        Assert.NotNull(target);

        vm.LanguageSearch = "日";

        Assert.Single(vm.Languages);
        Assert.Equal("ja", vm.Languages[0].Abbreviation);
        Assert.Same(target, vm.SelectedLanguage);

        vm.LanguageSearch = string.Empty;
        Assert.Equal(102, vm.Languages.Count);
    }

    [Fact]
    public async Task Translate_UsesSnapshottedModelAndPromptWhileServerStarts()
    {
        var hyMt3 = TranslationModel("hy-mt3-flash:1.8b", "hy-mt3");
        var hyMt2 = TranslationModel("hy-mt2-flash:1.8b", "hy-mt2");
        var catalog = new MutableCatalog([hyMt3, hyMt2]);
        var host = new GateHost();
        var client = new RecordingClient();
        var vm = new TranslationViewModel(
            client, catalog, host, new QuietNotifications(), NullLogger<TranslationViewModel>.Instance);
        await vm.ActivateAsync();
        vm.SourceText = "你好";

        var task = vm.TranslateCommand.ExecuteAsync(null);
        await host.StartEntered;
        vm.SelectedModel = vm.TranslationModels.Single(m => m.Tag.StartsWith("hy-mt2"));
        Assert.True(vm.IsTranslating);
        host.Release();
        await task;

        var request = Assert.Single(client.Requests);
        Assert.Equal("hy-mt3-flash:1.8b", request.Model);
        Assert.Equal(
            "Translate the following text into English. Note that you should only output " +
            "the translated result without any additional explanation.",
            request.Messages[0].Content);
        Assert.Equal("hy-mt3-flash:1.8b", host.CurrentSettings?.ChatModel);
        Assert.Equal("译文一", vm.ResultText);
    }

    [Fact]
    public async Task Reactivate_ReloadsTranslationModels()
    {
        var catalog = new MutableCatalog([TranslationModel("hy-mt3-flash:1.8b", "hy-mt3")]);
        var vm = CreateViewModel(new RecordingClient(), catalog);
        await vm.ActivateAsync();
        Assert.Single(vm.TranslationModels);

        var hyMt2 = TranslationModel("hy-mt2-flash:1.8b", "hy-mt2");
        catalog.Set([TranslationModel("hy-mt3-flash:1.8b", "hy-mt3"), hyMt2]);
        await vm.ActivateAsync();
        Assert.Equal(2, vm.TranslationModels.Count);

        catalog.Set([hyMt2]);
        await vm.ActivateAsync();
        Assert.Single(vm.TranslationModels);
        Assert.Equal("hy-mt2-flash:1.8b", vm.SelectedModel?.Tag);
        Assert.Equal(38, vm.Languages.Count);
    }

    [Fact]
    public async Task Stop_CancelsInFlightTranslation()
    {
        var client = new RecordingClient { BlockUntilCancelled = true };
        var vm = CreateViewModel(client, TranslationModel());
        await vm.ActivateAsync();
        vm.SourceText = "你好";

        var task = vm.TranslateCommand.ExecuteAsync(null);
        await client.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.StopCommand.Execute(null);
        await task;

        Assert.Equal("已停止", vm.StatusText);
        Assert.False(vm.IsTranslating);
        Assert.False(vm.HasResult);
    }

    [Fact]
    public async Task HyMt2_RequestUsesItsOwnPromptAndLanguageSubset()
    {
        var client = new RecordingClient();
        var vm = CreateViewModel(client, TranslationModel("hy-mt2-flash:1.8b", "hy-mt2"));
        await vm.ActivateAsync();
        Assert.Equal(38, vm.Languages.Count);
        vm.SourceText = "hello";

        await vm.TranslateCommand.ExecuteAsync(null);

        var request = Assert.Single(client.Requests);
        Assert.Equal("hy-mt2-flash:1.8b", request.Model);
        Assert.Equal(
            "Translate the following segment into English, without additional explanation.",
            request.Messages[0].Content);
    }

    [Fact]
    public async Task LoadHistory_MatchesTraditionalChineseAliasAcrossFamilies()
    {
        var hyMt3 = TranslationModel("hy-mt3-flash:1.8b", "hy-mt3");
        var hyMt2 = TranslationModel("hy-mt2-flash:1.8b", "hy-mt2");
        var catalog = new MutableCatalog([hyMt3, hyMt2]);
        var vm = CreateViewModel(new RecordingClient(), catalog);
        await vm.ActivateAsync();
        vm.SelectedModel = vm.TranslationModels.Single(m => m.Tag.StartsWith("hy-mt2"));

        var fromHyMt3 = new TranslationHistoryRow
        {
            Source = "原文",
            Result = "譯文",
            TargetLanguage = "繁体中文",
            TargetAbbreviation = "zh-TR",
            Model = "hy-mt3-flash:1.8b",
            Time = "10:00",
        };
        vm.LoadHistoryCommand.Execute(fromHyMt3);
        Assert.Equal("zh-Hant", vm.SelectedLanguage?.Abbreviation);
        Assert.Equal("目标：繁体中文", vm.ResultMeta);

        vm.SelectedModel = vm.TranslationModels.Single(m => m.Tag.StartsWith("hy-mt3"));
        var fromHyMt2 = new TranslationHistoryRow
        {
            Source = "原文",
            Result = "譯文",
            TargetLanguage = "繁体中文",
            TargetAbbreviation = "zh-Hant",
            Model = "hy-mt2-flash:1.8b",
            Time = "10:05",
        };
        vm.LoadHistoryCommand.Execute(fromHyMt2);
        Assert.Equal("zh-TR", vm.SelectedLanguage?.Abbreviation);
        Assert.Equal("目标：繁体中文", vm.ResultMeta);
    }

    [Fact]
    public void Parameters_RejectNonFiniteValuesAndCountOnlyValidEdits()
    {
        var parameters = new TranslationParameters();

        parameters.TemperatureText = "NaN";
        parameters.TopPText = "Infinity";
        parameters.RepetitionPenaltyText = "NaN";
        Assert.Equal(TranslationParameters.DefaultTemperature, parameters.Temperature);
        Assert.Equal(TranslationParameters.DefaultTopP, parameters.TopP);
        Assert.Equal(TranslationParameters.DefaultRepetitionPenalty, parameters.RepetitionPenalty);

        parameters.TemperatureText = "0.45";
        parameters.TopPText = "0.25";
        parameters.RepetitionPenaltyText = "1.2";
        Assert.Equal(0.45, parameters.Temperature);
        Assert.Equal(0.25, parameters.TopP);
        Assert.Equal(1.2, parameters.RepetitionPenalty);
        Assert.Equal(3, parameters.ChangedCount);

        parameters.MaxTokensText = "abc";
        parameters.SeedText = "not-a-number";
        Assert.Equal(3, parameters.ChangedCount);
        Assert.Equal("3 项修改", parameters.BadgeText);

        parameters.MaxTokensText = "256";
        Assert.Equal(4, parameters.ChangedCount);
        parameters.MaxTokensText = "0";
        Assert.Equal(3, parameters.ChangedCount);
        parameters.SeedText = "42";
        Assert.Equal(4, parameters.ChangedCount);
        Assert.Null(parameters.MaxTokens);
        Assert.Equal(42, parameters.Seed);
    }

    private static TranslationViewModel CreateViewModel(
        IFlmServerClient client,
        FlmModel model) =>
        CreateViewModel(client, new StubCatalog([model]));

    private static TranslationViewModel CreateViewModel(
        IFlmServerClient client,
        IModelCatalog catalog) =>
        new(client, catalog, new StubHost(), new QuietNotifications(),
            NullLogger<TranslationViewModel>.Instance);

    private static FlmModel TranslationModel(
        string tag = "hy-mt3-flash:1.8b",
        string family = "hy-mt3") => new()
    {
        Tag = tag,
        Family = family,
        Kind = FlmModelKind.Llm,
        IsInstalled = true,
        Labels = ["translation", "single-turn"],
    };

    private sealed class StubCatalog(IReadOnlyList<FlmModel> models) : IModelCatalog
    {
        public IReadOnlyList<FlmModel> Models => models;

        public IReadOnlyList<FlmModel> Installed => models;

        public DateTimeOffset? LoadedAt => DateTimeOffset.Now;

        public string? LastError => null;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<FlmModel>> GetAsync(
            bool forceReload = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(models);
    }

    private sealed class MutableCatalog(IReadOnlyList<FlmModel> models) : IModelCatalog
    {
        private IReadOnlyList<FlmModel> _models = models;

        public IReadOnlyList<FlmModel> Models => _models;

        public IReadOnlyList<FlmModel> Installed => _models.Where(m => m.IsInstalled).ToList();

        public DateTimeOffset? LoadedAt => DateTimeOffset.Now;

        public string? LastError => null;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public void Set(IReadOnlyList<FlmModel> models) => _models = models;

        public Task<IReadOnlyList<FlmModel>> GetAsync(
            bool forceReload = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_models);
    }

    private sealed class GateHost : IFlmServerHost
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task StartEntered => _started.Task;

        public ServerState State { get; private set; } = ServerState.Stopped;

        public IReadOnlyList<string> Arguments => [];

        public ServeSettings? CurrentSettings { get; private set; }

        public event EventHandler<ServerState>? StateChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<FlmOutputLine>? LogReceived
        {
            add { }
            remove { }
        }

        public void Release() => _release.TrySetResult();

        public async Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
        {
            CurrentSettings = settings;
            _started.TrySetResult();
            await _release.Task.ConfigureAwait(true);
            State = ServerState.Running;
            return true;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            State = ServerState.Stopped;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubHost : IFlmServerHost
    {
        public ServerState State { get; private set; } = ServerState.Running;

        public IReadOnlyList<string> Arguments => [];

        public ServeSettings? CurrentSettings { get; private set; } = new()
        {
            ChatModel = "hy-mt3-flash:1.8b",
        };

        public event EventHandler<ServerState>? StateChanged;

        public event EventHandler<FlmOutputLine>? LogReceived
        {
            add { }
            remove { }
        }

        public Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
        {
            CurrentSettings = settings;
            State = ServerState.Running;
            StateChanged?.Invoke(this, State);
            return Task.FromResult(true);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            State = ServerState.Stopped;
            StateChanged?.Invoke(this, State);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class QuietNotifications : INotificationService
    {
        public event EventHandler<ToastMessage>? Raised
        {
            add { }
            remove { }
        }

        public void Info(string title, string? detail = null)
        {
        }

        public void Success(string title, string? detail = null)
        {
        }

        public void Warning(string title, string? detail = null)
        {
        }

        public void Error(string title, string? detail = null)
        {
        }
    }

    private sealed class RecordingClient : IFlmServerClient
    {
        public List<ChatRequest> Requests { get; } = [];

        public TaskCompletionSource Requested { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool BlockUntilCancelled { get; set; }

        public FlmServerOptions Options { get; } = new();

        public void Reconfigure(FlmServerOptions options)
        {
        }

        public Task<HealthStatus?> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<HealthStatus?>(new(true, "1.0.14", 200));

        public Task<string?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("1.0.14");

        public Task<IReadOnlyList<ServerModelInfo>> GetModelsAsync(
            bool installedOnly = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ServerModelInfo>>([]);

        public Task<DeviceSnapshot?> GetDevicesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<DeviceSnapshot?>(null);

        public Task<IReadOnlyList<LoadedModel>> GetRunningModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LoadedModel>>([]);

        public async IAsyncEnumerable<ChatStreamChunk> StreamChatAsync(
            ChatRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (BlockUntilCancelled)
            {
                Requested.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            yield return ChatStreamChunk.OfText("译文");
            yield return ChatStreamChunk.OfText("一");
            yield return ChatStreamChunk.Usage(3, 5);
            await Task.CompletedTask;
        }

        public Task<ChatCompletionResult> CompleteChatAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatCompletionResult(true, "ok", "done", 1, 1));

        public async IAsyncEnumerable<TranscriptionChunk> TranscribeAsync(
            TranscriptionRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
