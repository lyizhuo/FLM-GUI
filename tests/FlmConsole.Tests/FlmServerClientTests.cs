using System.Net;
using System.Net.Http;
using FlmConsole.Core.Http;

namespace FlmConsole.Tests;

/// <summary>
/// The server client is reconfigured when the user picks a different port.
/// HttpClient's BaseAddress/Timeout cannot be changed after the first request,
/// so the client must use absolute request URIs instead.
/// </summary>
public class FlmServerClientTests
{
    [Fact]
    public async Task Reconfigure_SwitchesPortAfterARequest()
    {
        var handler = new RecordingHandler("""{"version":"1.0.14"}""");
        using var http = new HttpClient(handler);
        var client = new FlmServerClient(http);

        Assert.Equal("1.0.14", await client.GetVersionAsync());

        client.Reconfigure(new FlmServerOptions { Host = "127.0.0.1", Port = 52626 });
        Assert.Equal("1.0.14", await client.GetVersionAsync());

        Assert.Equal(2, handler.Uris.Count);
        Assert.Equal(52625, handler.Uris[0].Port);
        Assert.Equal(52626, handler.Uris[1].Port);
    }

    private sealed class RecordingHandler(string responseBody) : HttpMessageHandler
    {
        public List<Uri> Uris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }
}
