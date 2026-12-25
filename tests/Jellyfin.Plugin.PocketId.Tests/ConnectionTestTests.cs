using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Jellyfin.Plugin.PocketId.Admin;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.Testing;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>The server makes the request, so it must stay small, short and silent about what it found.</summary>
public sealed class ConnectionTestTests : HostTest
{
    [Fact]
    public async Task The_result_is_one_fixed_word()
    {
        Assert.Equal("""{"result":"Ok"}""", await TestAsync(Host.Issuer.Issuer));
        Assert.Equal("""{"result":"Ok"}""", await TestAsync(Host.Issuer.Issuer + "/"));
        Assert.Equal("""{"result":"Ok"}""", await TestAsync(null));
        Assert.Equal("""{"result":"NotSignInService"}""", await TestAsync(Host.PublicUrl));
        Host.Issuer.IsDown = true;
        Assert.Equal("""{"result":"NotSignInService"}""", await TestAsync(Host.Issuer.Issuer));
        Assert.Equal("""{"result":"Unreachable"}""", await TestAsync("http://localhost:1"));
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("https://user:pass@example.com")]
    [InlineData("https://example.com?x=1")]
    [InlineData("file:///etc/hosts")]
    [InlineData("")]
    public async Task Only_addresses_that_could_be_saved_are_tested(string address)
    {
        using var response = await SendAsync(address);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("""{"errors":{"issuerUrl":""", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redirects_and_addresses_in_the_answer_are_not_followed()
    {
        await using var redirect = await StartAsync(c =>
        {
            c.Response.Redirect(Host.Issuer.Issuer + c.Request.Path);
            return Task.CompletedTask;
        });
        Assert.Equal("""{"result":"NotSignInService"}""", await TestAsync(redirect.Address));

        // It gives its own address as the issuer, but keys somewhere else.
        await using var elsewhere = await StartAsync(c => c.Response.WriteAsJsonAsync(new Dictionary<string, string>
        {
            ["issuer"] = $"http://{c.Request.Host}",
            ["authorization_endpoint"] = $"http://{c.Request.Host}/authorize",
            ["token_endpoint"] = $"http://{c.Request.Host}/token",
            ["jwks_uri"] = Host.Issuer.Issuer + "/jwks",
        }));
        Assert.Equal("""{"result":"OtherAddress"}""", await TestAsync(elsewhere.Address));
        Assert.Equal((0, 0), (Host.Issuer.DiscoveryRequests, Host.Issuer.KeyRequests));

        await using var other = await StartAsync(c => c.Response.WriteAsync(
            JsonSerializer.Serialize(new { issuer = "https://id.example.com" })));
        Assert.Equal("""{"result":"OtherAddress"}""", await TestAsync(other.Address));
    }

    [Fact]
    public async Task A_large_answer_is_not_read_to_the_end()
    {
        long sent = 0;
        await using var large = await StartAsync(async c =>
        {
            var part = new byte[65536];
            for (; sent < 200_000_000 && !c.RequestAborted.IsCancellationRequested; sent += part.Length)
            {
                await c.Response.Body.WriteAsync(part, c.RequestAborted);
            }
        });
        Assert.Equal("""{"result":"NotSignInService"}""", await TestAsync(large.Address));
        Assert.InRange(sent, 1, 50_000_000);
    }

    [Fact]
    public async Task A_slow_answer_ends_in_time_and_only_one_test_runs()
    {
        var asked = new TaskCompletionSource();
        await using var slow = await StartAsync(async c =>
        {
            asked.TrySetResult();
            while (!c.RequestAborted.IsCancellationRequested)
            {
                // Never silent for long, so a limit on silence would not be enough.
                await c.Response.WriteAsync(" ", c.RequestAborted);
                await c.Response.Body.FlushAsync(c.RequestAborted);
                await Task.Delay(50, c.RequestAborted);
            }
        });
        using var client = new PocketIdClient(TimeProvider.System);
        using var test = new ConnectionTest(client) { Limit = TimeSpan.FromSeconds(1) };
        var watch = Stopwatch.StartNew();
        var first = test.RunAsync(slow.Address, CancellationToken.None);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ConnectionResult.Busy, await test.RunAsync(Host.Issuer.Issuer, CancellationToken.None));
        Assert.Equal(ConnectionResult.Unreachable, await first.WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.8, 8);
        Assert.Equal(ConnectionResult.Ok, await test.RunAsync(Host.Issuer.Issuer, CancellationToken.None));
    }

    private static async Task<SmallServer> StartAsync(RequestDelegate answer)
    {
        WebApplication app = null!;
        var address = await LocalPort.StartAsync(async url =>
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            app = builder.Build();
            app.Urls.Add(url);
            app.Run(answer);
            await app.StartAsync();
        });
        return new SmallServer(app, address);
    }

    private Task<HttpResponseMessage> SendAsync(string? address) =>
        Browser.SendAsync(HttpMethod.Post, "/PocketId/admin/connection-test", new { issuerUrl = address }, PluginHost.ApiKey);

    private async Task<string> TestAsync(string? address)
    {
        using var response = await SendAsync(address);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private sealed record SmallServer(WebApplication App, string Address) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }
}
