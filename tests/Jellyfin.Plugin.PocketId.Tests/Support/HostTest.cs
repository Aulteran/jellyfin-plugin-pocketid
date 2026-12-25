using System.Net;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>Base for tests that need <see cref="PluginHost"/>.</summary>
public abstract class HostTest : IAsyncLifetime
{
    private protected PluginHost Host { get; private set; } = null!;

    private protected TestBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Host = await PluginHost.StartAsync();
        Browser = Host.NewBrowser();
    }

    public async Task DisposeAsync()
    {
        Browser.Dispose();
        await Host.DisposeAsync();
    }

    /// <summary>Checks a refusal in JSON or on a page, and that the page tells no more than it should.</summary>
    private protected static async Task AssertRefusedAsync(HttpResponseMessage response, HttpStatusCode status, string expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.Dispose();
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        if (response.Content.Headers.ContentType!.MediaType == "application/json")
        {
            Assert.Equal(expected, JsonNode.Parse(body)!["error"]!.GetValue<string>());
        }
        else
        {
            Assert.Contains($"<h1>{expected}</h1>", body, StringComparison.Ordinal);
            Assert.Contains("data-ticket=\"\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);
        }
    }
}
