using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Admin;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.Mvc.Routing;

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
        { "GET", "users" },
        { "POST", "connection-test" },
        { "GET", "login-button" },
        { "POST", "login-button" },
        { "DELETE", "login-button" },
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
    public void The_list_above_is_complete()
    {
        var actions = typeof(AdminController).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(AdminController).Namespace)
            .SelectMany(t => t.GetMethods())
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => $"{a.HttpMethods.Single()} {a.Template!.Replace("{userId:guid}", "11111111-1111-1111-1111-111111111111", StringComparison.Ordinal)}");
        Assert.Equal(actions.Order(), Endpoints().Select(e => $"{e[0]} {e[1]}").Order());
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
        Assert.Equal("https://example.com/jellyfin/PocketId/callback", settings["callbackUrl"]!.GetValue<string>());
        Assert.Equal("https://example.com/jellyfin/PocketId/backchannel-logout", settings["logoutUrl"]!.GetValue<string>());
        foreach (var path in Endpoints().Where(e => (string)e[0] == "GET").Select(e => (string)e[1]))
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
        Assert.Equal(
            """{"store":"Damaged","isSetUp":false,"jellyfinVersion":"12.0.0","lastTestedVersion":"12.4","isNewerThanTested":false}""",
            await status.Content.ReadAsStringAsync());
        using var links = await browser.SendAsync(HttpMethod.Get, "/PocketId/admin/links", null, PluginHost.ApiKey);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, links.StatusCode);
    }

    [Fact]
    public async Task Users_are_listed_with_who_needs_a_password_and_who_can_be_the_recovery_administrator()
    {
        var recovery = Host.Jellyfin.Add("recovery", admin: true);
        var linked = Host.Jellyfin.Add("linked", admin: true);
        Host.Jellyfin.Add("Admin2", admin: true);
        Host.Jellyfin.Add("closed", admin: true, disabled: true);
        Host.Jellyfin.Add("local");
        Host.Configure(s => s with { RecoveryAdminId = recovery.Id });
        await SendAsync("PUT", $"links/{linked.Id}", new { subject = "someone" });

        var users = JsonNode.Parse((await SendAsync("GET", "users")).Body)!.AsArray().Select(u =>
            $"{u!["name"]} admin={u["isAdministrator"]} disabled={u["isDisabled"]} linked={u["isLinked"]} recovery={u["canBeRecoveryAdmin"]} needs={u["needsPassword"]}");
        Assert.Equal(
            [
                "Admin2 admin=true disabled=false linked=false recovery=true needs=true",
                "closed admin=true disabled=true linked=false recovery=false needs=true",
                "linked admin=true disabled=false linked=true recovery=false needs=false",
                "local admin=false disabled=false linked=false recovery=false needs=true",
                "recovery admin=true disabled=false linked=false recovery=true needs=false",
            ],
            users);
    }

    [Fact]
    public async Task Problems_in_the_setup_are_warnings()
    {
        Assert.Empty(await WarningsAsync());

        // Another Pocket ID: the links of the old one do not work any more.
        var user = Host.Jellyfin.Add("someone");
        await SendAsync("PUT", $"links/{user.Id}", new { subject = "someone" });
        Host.Configure(s => s with { IssuerUrl = "https://id.example.com" });
        Assert.Equal(["linkedToOtherIssuer 1"], await WarningsAsync());
        await SendAsync("DELETE", $"links/{user.Id}");

        // Without a group, syncing gives nobody access.
        using var sync = Host.NewSync();
        Assert.Empty(await WarningsAsync());
        Host.Configure(s => s with { ScimGroupId = null });
        Assert.Equal(["scimGroupNotChosen "], await WarningsAsync());
        Host.Configure(s => s);
        sync.Groups[PluginHost.GroupId] = "Jellyfin Users";
        await sync.SyncAsync();
        Assert.Empty(await WarningsAsync());
        Host.Configure(s => s with { GroupName = "family" });
        Assert.Equal(["scimGroupLooksDifferent Jellyfin Users"], await WarningsAsync());
        Host.Configure(s => s with { ScimGroupId = "another" });
        Assert.Equal(["scimGroupNotSent "], await WarningsAsync());
        Host.Configure(s => s);

        Host.Jellyfin.Version = new Version(12, 5, 1);
        Assert.Equal(["jellyfinNotTested 12.5.1"], await WarningsAsync());
    }

    [Theory]
    [InlineData(nameof(IJellyfinServer.SecureNewAccountAsync))]
    [InlineData(nameof(IJellyfinServer.RenameAsync))]
    public async Task An_account_left_behind_is_a_warning_unless_it_is_still_needed(string failing)
    {
        // What is stored about the account stays, before it is linked and after, and the work goes on later.
        Host.Jellyfin.Before = step => _ = step == failing ? throw new IOException() : 0;
        (await Browser.GetAsync(await Browser.AuthorizeAsync())).Dispose();
        var setup = Assert.Single(Host.Jellyfin.Users);
        Assert.StartsWith("pocketid-setup-", setup.Name, StringComparison.Ordinal);
        Assert.Empty(await WarningsAsync());

        // Without that, nobody will ever need it.
        Host.Store.Update(s => s with { Setups = [], Links = [] });
        var warning = Assert.Single(JsonNode.Parse((await SendAsync("GET", "warnings")).Body)!.AsArray())!;
        Assert.Equal(("setupAccountLeftOver", setup.Id), (warning["kind"]!.GetValue<string>(), warning["userId"]!.GetValue<Guid>()));
    }

    [Theory]
    [InlineData("jellyfin-users", "Jellyfin users", true)]
    [InlineData("jellyfin_users", "Jellyfin-Users!", true)]
    [InlineData("family", "The family", false)]
    [InlineData("family", "", false)]
    public void Group_names_are_compared_loosely(string name, string friendlyName, bool same) =>
        Assert.Equal(same, AdminWarnings.LooksLikeSameGroup(name, friendlyName));

    [Theory]
    [InlineData("12.0.0", false)]
    [InlineData("12.4.0", false)]
    [InlineData("12.4.9", false)]
    [InlineData("12.5.0", true)]
    [InlineData("13.0.0", true)]
    public async Task A_Jellyfin_that_was_not_tested_is_logged_once_at_start_even_if_the_data_is_damaged(string version, bool warned)
    {
        await using var host = await PluginHost.StartAsync(setUp: false, "{", Version.Parse(version));
        Assert.Equal(warned ? 1 : 0, host.Log.Text.Split("This plugin was tested with Jellyfin up to 12.4").Length - 1);
        using var browser = host.NewBrowser();
        using var status = await browser.SendAsync(HttpMethod.Get, "/PocketId/admin/status", null, PluginHost.ApiKey);
        Assert.Equal(warned, JsonNode.Parse(await status.Content.ReadAsStringAsync())!["isNewerThanTested"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_login_button_is_added_corrected_and_removed()
    {
        Host.Jellyfin.LoginText = "Welcome to *our* server.";
        var none = JsonNode.Parse((await SendAsync("GET", "login-button")).Body)!;
        Assert.Equal("None", none["state"]!.GetValue<string>());
        Assert.Contains($"action=\"{Host.PublicUrl}/PocketId/start\"", none["html"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("Current", await ButtonAsync("POST"));
        Assert.Equal(none["html"]!.GetValue<string>() + "\n\nWelcome to *our* server.", Host.Jellyfin.LoginText);
        Assert.Empty(await WarningsAsync());

        // A new public address must not leave an old button behind in silence.
        Host.Configure(s => s with { PublicUrl = "https://example.com/new" });
        Assert.Equal("OldAddress", await ButtonAsync("GET"));
        Assert.Equal(["loginButtonOldAddress "], await WarningsAsync());
        Assert.Equal("Current", await ButtonAsync("POST"));
        Assert.Empty(await WarningsAsync());
        Assert.Equal("None", await ButtonAsync("DELETE"));
        Assert.Equal("Welcome to *our* server.", Host.Jellyfin.LoginText);

        // Not ours any more.
        Assert.Equal("Current", await ButtonAsync("POST"));
        var edited = Host.Jellyfin.LoginText = Host.Jellyfin.LoginText!.Replace("Sign in with Pocket ID", "Family login", StringComparison.Ordinal);
        Assert.Equal("Edited", await ButtonAsync("GET"));
        Assert.Empty(await WarningsAsync());
        foreach (var method in new[] { "POST", "DELETE" })
        {
            var (code, body) = await SendAsync(method, "login-button");
            Assert.Equal((HttpStatusCode.Conflict, "button_edited"), (code, JsonNode.Parse(body)!["error"]!.GetValue<string>()));
        }

        Host.Configure(s => s with { PublicUrl = "https://example.com/other" });
        Assert.Equal(["loginButtonOldAddress "], await WarningsAsync());
        Assert.Equal(edited, Host.Jellyfin.LoginText);

        async Task<string> ButtonAsync(string method) =>
            JsonNode.Parse((await SendAsync(method, "login-button")).Body)!["state"]!.GetValue<string>();
    }

    [Fact]
    public async Task Without_settings_there_is_no_button()
    {
        await using var host = await PluginHost.StartAsync(setUp: false);
        using var browser = host.NewBrowser();
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            using var response = await browser.SendAsync(method, "/PocketId/admin/login-button", null, PluginHost.ApiKey);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        Assert.Null(host.Jellyfin.LoginText);
    }

    /// <summary>Gets the warnings, and checks that the page has a text for each.</summary>
    private async Task<List<string>> WarningsAsync()
    {
        var warnings = JsonNode.Parse((await SendAsync("GET", "warnings")).Body)!.AsArray();
        Assert.All(warnings, w => Assert.Contains($"    {w!["kind"]}: ", AdminPageTests.Script, StringComparison.Ordinal));
        return [.. warnings.Select(w => $"{w!["kind"]} {w["detail"]}")];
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
