using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>The admin page and the login button in the real Jellyfin.</summary>
[Trait("Lab", "Plugin")]
public class AdminPageTests(ITestOutputHelper output) : SignInTest(output)
{
    [Fact]
    public async Task Anybody_can_get_the_page_and_it_holds_nothing()
    {
        foreach (var (name, type) in new[] { ("PocketId", "text/html"), ("PocketId.js", "application/javascript") })
        {
            using var response = await Lab.Http.GetAsync(new Uri($"{Lab.JellyfinUrl}/web/ConfigurationPage?name={name}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
            var text = await response.Content.ReadAsStringAsync();
            foreach (var secret in new[] { Lab.ClientId, Lab.ClientSecret, Lab.GroupId, Lab.PocketIdUrl, Lab.JellyfinUser("recovery").Name })
            {
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            }
        }

        var pages = await Lab.JellyfinAsync(
            HttpMethod.Get, "/web/ConfigurationPages?enableInMainMenu=true", null, await Lab.JellyfinAdminTokenAsync());
        Assert.Contains(pages!.AsArray(), p => Text(p!["DisplayName"]) == "Pocket ID");
        Evidence("Jellyfin serves both files without a login. They hold no setting and no name");
    }

    [Theory]
    [InlineData("GET", "status")]
    [InlineData("GET", "settings")]
    [InlineData("GET", "users")]
    [InlineData("GET", "warnings")]
    [InlineData("POST", "connection-test")]
    [InlineData("GET", "login-button")]
    [InlineData("POST", "login-button")]
    [InlineData("DELETE", "login-button")]
    public async Task Only_administrators_get_the_data(string method, string path)
    {
        var viewer = Lab.JellyfinUser("viewer");
        var (_, token) = await PasswordAsync(viewer.Name, viewer.Password);
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(new HttpMethod(method), "/PocketId/admin/" + path, null, token));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(new HttpMethod(method), "/PocketId/admin/" + path, null, null));
        Evidence($"{method} {path}: 401 signed out, 403 for an ordinary user");
    }

    [Fact]
    public async Task The_page_gets_the_real_version_users_and_connection()
    {
        var status = await AdminAsync(HttpMethod.Get, "status");
        Assert.StartsWith("12.", Text(status!["jellyfinVersion"]), StringComparison.Ordinal);
        Assert.False(status["isNewerThanTested"]!.GetValue<bool>());

        var users = (await AdminAsync(HttpMethod.Get, "users"))!.AsArray();
        var recovery = Assert.Single(users, u => Text(u!["name"]) == Lab.JellyfinUser("recovery").Name)!;
        Assert.True(recovery["canBeRecoveryAdmin"]!.GetValue<bool>());
        Assert.False(recovery["needsPassword"]!.GetValue<bool>());
        var admin = Assert.Single(users, u => Text(u!["name"]) == Lab.JellyfinUser("admin").Name)!;
        Assert.True(admin["needsPassword"]!.GetValue<bool>());

        Assert.Equal("Ok", Text((await AdminAsync(HttpMethod.Post, "connection-test", new { }))!["result"]));
        Assert.Equal("NotSignInService", Text((await AdminAsync(HttpMethod.Post, "connection-test", new { issuerUrl = Lab.JellyfinUrl }))!["result"]));
        Evidence($"Jellyfin {Text(status["jellyfinVersion"])}; the connection test reaches the real Pocket ID");
    }

    [Fact]
    public async Task The_login_button_leaves_the_rest_of_the_branding_alone()
    {
        const string Text1 = "Welcome to *our* server.\n\n<b>Rules</b> are on the wall.";
        const string Css = ".lab { color: red; }";
        var before = (await Lab.JellyfinAsync(HttpMethod.Get, "/Branding/Configuration"))!;
        await SaveAsync(Text1, Css);
        try
        {
            var html = Text((await AdminAsync(HttpMethod.Post, "login-button"))!["html"]);
            Assert.Contains($"action=\"{Lab.JellyfinUrl}/PocketId/start\"", html, StringComparison.Ordinal);
            Assert.Equal((html + "\n\n" + Text1, Css), await ReadAsync());
            Assert.Equal("Current", Text((await AdminAsync(HttpMethod.Get, "login-button"))!["state"]));

            // As Jellyfin's own page saves it, with something else changed.
            await SaveAsync(html + "\n\n" + Text1 + " Really.", Css);
            Assert.Equal("None", Text((await AdminAsync(HttpMethod.Delete, "login-button"))!["state"]));
            Assert.Equal((Text1 + " Really.", Css), await ReadAsync());
            Evidence("added in front of the text, removed again; the text, a later change and the CSS are untouched");
        }
        finally
        {
            await SaveAsync((string?)before["LoginDisclaimer"], (string?)before["CustomCss"]);
        }

        async Task SaveAsync(string? text, string? css) => await Lab.JellyfinAsync(
            HttpMethod.Post, "/System/Configuration/Branding", new { LoginDisclaimer = text, CustomCss = css, SplashscreenEnabled = false }, await Lab.JellyfinAdminTokenAsync());

        // Without a login, as the login page does.
        async Task<(string, string)> ReadAsync()
        {
            var branding = (await Lab.JellyfinAsync(HttpMethod.Get, "/Branding/Configuration"))!;
            return (Text(branding["LoginDisclaimer"]), Text(branding["CustomCss"]));
        }
    }
}
