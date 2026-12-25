using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

public sealed class AdminTests : HostTest
{
    public static TheoryData<string, string> Endpoints() => new()
    {
        { "GET", "status" },
        { "GET", "settings" },
        { "PUT", "settings" },
        { "GET", "links" },
        { "PUT", "links/11111111-1111-1111-1111-111111111111" },
        { "DELETE", "links/11111111-1111-1111-1111-111111111111" },
        { "GET", "waiting" },
        { "POST", "waiting/create" },
        { "POST", "waiting/dismiss" },
        { "GET", "warnings" },
        { "GET", "passwords" },
        { "PUT", "passwords" },
        { "GET", "scim" },
        { "POST", "scim/token" },
        { "DELETE", "scim/token" },
    };

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Only_administrators_get_in(string method, string path)
    {
        var user = Host.Jellyfin.NewToken(Host.Jellyfin.Add("ordinary").Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, path, new { }, null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, path, new { }, user)).Status);
    }

    [Fact]
    public async Task Settings_are_saved_and_the_secret_never_comes_back()
    {
        var recovery = Host.Jellyfin.Add("recovery", admin: true);
        var good = new
        {
            publicUrl = "https://example.com/jellyfin/",
            issuerUrl = "https://id.example.com",
            clientId = "client",
            clientSecret = "the-secret-value",
            groupName = "family",
            recoveryAdminId = recovery.Id,
        };
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("PUT", "settings", good)).Status);
        Assert.Equal("the-secret-value", Host.Store.Current.Settings!.ClientSecret);

        var (_, text) = await SendAsync("GET", "settings");
        var settings = JsonNode.Parse(text)!;
        Assert.Equal("https://example.com/jellyfin", settings["publicUrl"]!.GetValue<string>());
        Assert.Equal("family", settings["groupName"]!.GetValue<string>());
        Assert.True(settings["hasClientSecret"]!.GetValue<bool>());
        foreach (var path in new[] { "settings", "status", "links", "waiting" })
        {
            Assert.DoesNotContain("the-secret-value", (await SendAsync("GET", path)).Body, StringComparison.Ordinal);
        }

        var bad = await SendAsync("PUT", "settings", new { publicUrl = "http://example.com", clientSecret = " the-secret-value" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.NotNull(JsonNode.Parse(bad.Body)!["errors"]!["publicUrl"]);
        Assert.DoesNotContain("the-secret-value", bad.Body + Host.Log.Text, StringComparison.Ordinal);
        Assert.Equal("family", Host.Store.Current.Settings!.GroupName);
    }

    [Fact]
    public async Task Accounts_are_linked_and_unlinked()
    {
        var user = Host.Jellyfin.Add("someone");
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("PUT", $"links/{user.Id}", new { })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("PUT", $"links/{user.Id}", new { subject = Host.Issuer.Subject })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync("PUT", $"links/{user.Id}", new { subject = "other" })).Status);
        var token = (await Browser.SignInAsync())["accessToken"]!.GetValue<string>();
        Assert.Equal(user.Id, Host.Jellyfin.UserOfToken(token));
        var link = Assert.Single(JsonNode.Parse((await SendAsync("GET", "links")).Body)!.AsArray())!;
        Assert.Equal(user.Id, link["userId"]!.GetValue<Guid>());
        Assert.Equal("alice", link["username"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync("DELETE", $"links/{user.Id}")).Status);
        Assert.Null(Host.Jellyfin.UserOfToken(token));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("DELETE", $"links/{user.Id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("PUT", $"links/{Guid.NewGuid()}", new { subject = "other" })).Status);
    }

    [Fact]
    public async Task A_waiting_person_is_given_another_name_or_forgotten()
    {
        Host.Jellyfin.Add("alice");
        (await Browser.GetAsync(await Browser.AuthorizeAsync())).Dispose();
        var waiting = Assert.Single(JsonNode.Parse((await SendAsync("GET", "waiting")).Body)!.AsArray())!;
        Assert.Equal("UsernameTaken", waiting["reason"]!.GetValue<string>());
        var subject = waiting["subject"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync("POST", "waiting/create", new { subject, username = "alice" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("POST", "waiting/create", new { subject, username = "alice2" })).Status);
        Assert.Equal(
            Host.Jellyfin.FindByName("alice2")!.Id.ToString("N"), (await Browser.SignInAsync())["userId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("POST", "waiting/dismiss", new { subject })).Status);
    }

    [Fact]
    public async Task The_status_is_shown_when_the_data_is_damaged()
    {
        await using var host = await PluginHost.StartAsync(setUp: false, "{");
        using var browser = host.NewBrowser();
        using var status = await browser.SendAsync(HttpMethod.Get, "/PocketId/admin/status", null, PluginHost.ApiKey);
        Assert.Equal("""{"store":"Damaged","isSetUp":false}""", await status.Content.ReadAsStringAsync());
        using var links = await browser.SendAsync(HttpMethod.Get, "/PocketId/admin/links", null, PluginHost.ApiKey);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, links.StatusCode);
    }

    private Task<(HttpStatusCode Status, string Body)> SendAsync(string method, string path, object? body = null) =>
        SendAsync(method, path, body, PluginHost.ApiKey);

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, string path, object? body, string? token)
    {
        using var response = await Browser.SendAsync(
            new HttpMethod(method), "/PocketId/admin/" + path, method is "GET" or "DELETE" ? null : body, token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
