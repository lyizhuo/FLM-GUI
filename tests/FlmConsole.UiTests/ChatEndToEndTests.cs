using System.Net.Http;
using FlmConsole.App.Services;
using FlmConsole.App.ViewModels.Pages;
using FlmConsole.Core.Cli;
using FlmConsole.Core.Http;
using FlmConsole.Core.Server;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlmConsole.UiTests;

/// <summary>
/// End-to-end chat against a running server.
/// </summary>
/// <remarks>
/// Skips when nothing is listening, like the transcription E2E tests, so the
/// suite still passes on a machine without a loaded model. The test server must
/// have an installed LLM/VLM and one ASR sidecar is not enough.
/// </remarks>
[Collection("live-server")]
public class ChatEndToEndTests
{
    private static HttpClient CreateClient() => new()
    {
        BaseAddress = new Uri("http://127.0.0.1:52625"),
        Timeout = TimeSpan.FromMinutes(10),
    };

    private static async Task<bool> ServerIsUpAsync()
    {
        var client = new FlmServerClient(CreateClient());
        return await client.GetHealthAsync().ConfigureAwait(false) is not null;
    }

    [Fact]
    public async Task Send_StreamsReplyAndUsage()
    {
        if (!await ServerIsUpAsync())
        {
            return;
        }

        var locator = new FlmLocator(NullLogger<FlmLocator>.Instance);
        var cli = new FlmCli(locator, NullLogger<FlmCli>.Instance);
        var client = new FlmServerClient(CreateClient());

        var catalog = new ModelCatalog(cli, NullLogger<ModelCatalog>.Instance);
        var host = new AlreadyRunningHost();
        var vm = new ChatViewModel(
            client,
            catalog,
            host,
            new SilentNotifications(),
            NullLogger<ChatViewModel>.Instance);

        vm.SyncServerState(ServerState.Running);
        await vm.ActivateAsync();

        if (!vm.HasChatModels)
        {
            return; // server has no installed LLM/VLM; nothing to chat with
        }

        Assert.NotNull(vm.SelectedModel);
        Assert.True(vm.ServerReady);

        // The live server already has some LLM loaded; tell the host it matches
        // the picker so EnsureServerAsync reuses it instead of trying to restart.
        host.CurrentSettings = new ServeSettings
        {
            ChatModel = vm.SelectedModel!.Tag,
            Port = client.Options.Port,
            Host = client.Options.Host,
        };

        vm.Input = "Reply with exactly: hello.";
        Assert.True(vm.CanSend);

        await vm.SendCommand.ExecuteAsync(null);

        Assert.False(vm.IsGenerating);
        Assert.Equal(2, vm.Messages.Count);

        var reply = vm.Messages[^1];
        Assert.False(reply.IsUser);
        Assert.False(string.IsNullOrWhiteSpace(reply.Text), $"模型没有返回文本。状态：{vm.ContextUsage}");
        Assert.DoesNotContain("请求失败", reply.Text);
        Assert.Contains("tok/s", reply.Stats);
        Assert.Equal(0, host.StartCount);
    }

    /// <summary>
    /// A host that reports the externally started test server as already
    /// running, so chat never tries to spawn a second <c>flm serve</c>.
    /// </summary>
    private sealed class AlreadyRunningHost : IFlmServerHost
    {
        public ServerState State => ServerState.Running;

        public IReadOnlyList<string> Arguments => [];

        public ServeSettings? CurrentSettings { get; set; }

        public int StartCount { get; private set; }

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

        public Task<bool> StartAsync(ServeSettings settings, CancellationToken cancellationToken = default)
        {
            StartCount++;
            return Task.FromResult(false);
        }

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SilentNotifications : INotificationService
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
}
