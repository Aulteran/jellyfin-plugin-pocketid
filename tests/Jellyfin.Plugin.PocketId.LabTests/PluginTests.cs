using System.Net;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.PocketId.Testing;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Checks that need only the shipped plugin.</summary>
[Trait("Lab", "Plugin")]
public class PluginTests(ITestOutputHelper output) : LabTest(output)
{
    [Fact]
    public async Task Jellyfin_marks_the_plugin_active()
    {
        var plugins = await Lab.JellyfinAsync(HttpMethod.Get, "/Plugins", null, await Lab.JellyfinAdminTokenAsync());
        var plugin = Assert.Single(plugins!.AsArray(), p => Text(p!["Name"]) == "Pocket ID for Jellyfin (unofficial)");
        Assert.Equal("Active", Text(plugin!["Status"]));
    }

    [Fact]
    public void No_shipped_DLL_is_already_in_a_Jellyfin_server()
    {
        var plugins = Directory.GetDirectories(
            Path.Combine(Lab.Root, "data"), "PocketId_*", new EnumerationOptions { RecurseSubdirectories = true });
        var shipped = Directory.GetFiles(Assert.Single(plugins), "*.dll").Select(Path.GetFileName).ToHashSet();
        var servers = Directory.GetDirectories(Lab.Root, "jellyfin-*");
        Assert.NotEmpty(shipped);
        Assert.NotEmpty(servers);
        foreach (var server in servers)
        {
            var supplied = Directory.GetFiles(Path.Combine(server, "jellyfin"), "*.dll").Select(Path.GetFileName).ToList();
            Assert.Contains("MediaBrowser.Controller.dll", supplied);
            Assert.DoesNotContain(supplied, shipped.Contains);
            Evidence($"{Path.GetFileName(server)}: none of {string.Join(", ", shipped.Order())} is supplied by the server");
        }
    }

    [Fact]
    public async Task Pocket_ID_sign_in_works_without_a_passkey()
    {
        using var browser = new PocketIdBrowser(Lab);
        await browser.SignInAsync(Lab.PocketIdUser("alice"));
        var client = SeededClient();
        var state = await client.PrepareLoginAsync();
        Assert.False(state.IsError, state.Error);

        var callback = await browser.AuthorizeAsync(state.StartUrl);
        Assert.Equal("/PocketId/callback", callback.AbsolutePath);
        var result = await client.ProcessResponseAsync(callback.Query, state);

        Assert.False(result.IsError, result.Error);
        Assert.Equal(Lab.PocketIdUser("alice"), result.User.FindFirst("sub")!.Value);
        Evidence("one-time token -> session -> /authorize -> code -> signed ID token whose sub is the Pocket ID user ID");
    }

    [Fact]
    public async Task Pocket_ID_refuses_someone_outside_the_group()
    {
        using var browser = new PocketIdBrowser(Lab);
        await browser.SignInAsync(Lab.PocketIdUser("outsider"));
        var state = await SeededClient().PrepareLoginAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => browser.AuthorizeAsync(state.StartUrl));
        Assert.StartsWith("Pocket ID refused", error.Message, StringComparison.Ordinal);
        Evidence(error.Message);
    }

    private OidcClient SeededClient() => new(new OidcClientOptions
    {
        Authority = Lab.PocketIdUrl,
        ClientId = Lab.ClientId,
        ClientSecret = Lab.ClientSecret,
        RedirectUri = $"{Lab.JellyfinUrl}/PocketId/callback",
        Scope = "openid profile",
        LoadProfile = false,
        IdentityTokenValidator = new JwksIdentityTokenValidator(),
    });
}

/// <summary>Runs after the probe plugin has been removed.</summary>
[Trait("Lab", "ProbeRemoved")]
public class ProbeRemovedTests(ITestOutputHelper output) : LabTest(output)
{
    [Theory]
    [InlineData("records")]
    [InlineData("bearer")]
    [InlineData("scim/v2/Users")]
    [InlineData("assemblies")]
    public async Task Probe_endpoints_are_gone(string path)
    {
        using var response = await Lab.Http.GetAsync(new Uri($"{ProbeUrl}/{path}"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Passwords_are_refused_when_the_provider_is_missing()
    {
        var admin = await Lab.JellyfinAdminTokenAsync();
        var user = await CreateJellyfinUserAsync(admin, ProbeProvider);
        using var response = await Lab.JellyfinLoginAsync(user.Name, user.Password);
        await DeleteJellyfinUserAsync(admin, user.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Evidence("correct password, provider plugin removed: 401 (fails closed)");
    }
}
