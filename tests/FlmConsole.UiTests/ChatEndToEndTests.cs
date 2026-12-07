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
        var vm = new ChatViewModel(
            client,
            catalog,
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
