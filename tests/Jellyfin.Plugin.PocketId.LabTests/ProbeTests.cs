using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Proves the assumptions in docs/ASSUMPTIONS.md with the test-only probe plugin inside Jellyfin.</summary>
[Trait("Lab", "Probe")]
public class ProbeTests(ITestOutputHelper output) : LabTest(output)
{
    [Fact]
    public async Task A_Jellyfin_uses_a_provider_that_the_plugin_registers()
    {
        var admin = await Lab.JellyfinAdminTokenAsync();
        var providers = await Lab.JellyfinAsync(HttpMethod.Get, "/Auth/Providers", null, admin);
        var ids = providers!.AsArray().Select(p => Text(p!["Id"])).ToList();
        Assert.Contains(ProbeProvider, ids);
        Assert.DoesNotContain("Jellyfin.Plugin.PocketId.Probe.UnregisteredAuthenticationProvider", ids);

        var ordinary = await CreateJellyfinUserAsync(admin, null);
        var tied = await CreateJellyfinUserAsync(admin, ProbeProvider);
        using var ordinaryLogin = await Lab.JellyfinLoginAsync(ordinary.Name, ordinary.Password);
        using var tiedLogin = await Lab.JellyfinLoginAsync(tied.Name, tied.Password);
        var asked = (await RecordsAsync("password")).Select(r => Text(r["target"])).ToList();
        await DeleteJellyfinUserAsync(admin, ordinary.Id);
        await DeleteJellyfinUserAsync(admin, tied.Id);

        Assert.Equal(HttpStatusCode.OK, ordinaryLogin.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, tiedLogin.StatusCode);
        Assert.Contains(tied.Name, asked);
        Assert.DoesNotContain(ordinary.Name, asked);
        Evidence($"providers: {string.Join(", ", ids)}; default user 200, user tied to the probe 401 and the probe was asked");
    }

    [Fact]
    public async Task B_A_bearer_header_reaches_an_anonymous_controller()
    {
        var token = Guid.NewGuid().ToString();
        using var open = await GetWithBearerAsync("bearer", token);
        using var guarded = await GetWithBearerAsync("protected", token);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal($"Bearer {token}", await open.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, guarded.StatusCode);
        Evidence("[AllowAnonymous]: 200 with the header intact; the same request on [Authorize]: 401");
    }

    [Theory]
    [InlineData("application/scim+json", HttpStatusCode.Created)]
    [InlineData("application/scim+json; charset=utf-8", HttpStatusCode.Created)]
    [InlineData("text/plain", HttpStatusCode.UnsupportedMediaType)]
    public async Task C_SCIM_JSON_bodies_are_accepted(string contentType, HttpStatusCode expected)
    {
        using var content = new StringContent("""{"displayName":"content type check"}""", Encoding.UTF8);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        // A type of its own keeps this out of the lists that Pocket ID reads in the SCIM test.
        using var response = await Lab.Http.PostAsync(new Uri($"{ProbeUrl}/scim/v2/ContentTypeCheck"), content);
        Assert.Equal(expected, response.StatusCode);
        Evidence($"{contentType}: {(int)response.StatusCode}");
    }

    [Fact]
    public async Task D_The_libraries_work_inside_Jellyfin()
    {
        await using var scenario = await Scenario.CreateAsync(Lab, ProbeUrl);
        var subject = await SignInThroughJellyfinAsync(scenario);
        Assert.Equal(scenario.UserId, subject);

        var loaded = await Lab.JellyfinAsync(HttpMethod.Get, "/PocketIdProbe/assemblies");
        foreach (var assembly in loaded!.AsArray())
        {
            var name = Text(assembly!["name"]);
            var own = name != "Microsoft.Extensions.Logging.Abstractions";
            Assert.Equal(own, assembly["fromPluginFolder"]!.GetValue<bool>());
            Assert.Equal(own ? "plugin" : "server", Text(assembly["context"]));
            Evidence($"{name} {Text(assembly["version"])} from the {Text(assembly["context"])}");
        }

        Assert.Contains(loaded.AsArray(), a => Text(a!["name"]) == "Duende.IdentityModel.OidcClient");
        Assert.Contains(loaded.AsArray(), a => Text(a!["name"]) == "Microsoft.IdentityModel.JsonWebTokens");
        Evidence("OidcClient exchanged a real code and Microsoft.IdentityModel checked the real ID token, in Jellyfin's process");
    }

    [Fact]
    public async Task F_Pocket_ID_sends_SCIM_to_localhost()
    {
        await using var scenario = await Scenario.CreateAsync(Lab, ProbeUrl);
        var token = Guid.NewGuid().ToString();
        var provider = await Lab.PocketIdAsync(HttpMethod.Post, "/admin/scim/service-provider", new
        {
            endpoint = $"{ProbeUrl}/scim/v2",
            token,
            clientId = scenario.ClientId,
        });
        var sync = $"/admin/scim/service-provider/{Text(provider!["id"])}/sync";

        await Lab.PocketIdAsync(HttpMethod.Post, sync);
        var created = Assert.Single(await ScimAsync(token, "POST /PocketIdProbe/scim/v2/Users"));
        var user = JsonNode.Parse(Text(created["body"]))!;
        Assert.Equal(scenario.UserId, Text(user["externalId"]));
        Assert.True(user["active"]!.GetValue<bool>());
        Assert.Equal("application/scim+json", Text(created["contentType"]));

        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/user-groups/{scenario.GroupId}/users", new { userIds = Array.Empty<string>() });
        await Lab.PocketIdAsync(HttpMethod.Post, sync);
        Assert.Single(await ScimAsync(token, "DELETE /PocketIdProbe/scim/v2/Users/"));

        foreach (var record in await ScimAsync(token, string.Empty))
        {
            var type = record["contentType"] is { } value ? Text(value) : "no body";
            Evidence($"{Text(record["target"]).Replace(ProbeId(record), "{id}", StringComparison.Ordinal)} ({type})");
        }
    }

    [Fact]
    public async Task G_Pocket_ID_sends_logouts_with_and_without_sid_when_access_is_removed()
    {
        await using var scenario = await Scenario.CreateAsync(Lab, ProbeUrl);
        await SignInThroughJellyfinAsync(scenario);
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/user-groups/{scenario.GroupId}/users", new { userIds = Array.Empty<string>() });

        // The person is still signed in to Pocket ID, so two tokens come: one that ends everything and
        // one for the live session. Their order is not fixed.
        await WaitForLogoutAsync(scenario, withSid: false);
        await WaitForLogoutAsync(scenario, withSid: true);
    }

    [Fact]
    public async Task G_Pocket_ID_sends_a_logout_with_sid_when_a_session_ends()
    {
        await using var scenario = await Scenario.CreateAsync(Lab, ProbeUrl);
        using var browser = new PocketIdBrowser(Lab);
        await SignInThroughJellyfinAsync(scenario, browser);
        await browser.SignOutAsync();

        await WaitForLogoutAsync(scenario, withSid: true);
    }

    private static string ProbeId(JsonNode record)
    {
        var last = Text(record["target"]).Split('/')[^1];
        return Guid.TryParse(last, out _) ? last : "{id}";
    }

    private async Task<HttpResponseMessage> GetWithBearerAsync(string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ProbeUrl}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Lab.Http.SendAsync(request);
    }

    private async Task<List<JsonNode>> RecordsAsync(string kind)
    {
        var records = await Lab.JellyfinAsync(HttpMethod.Get, "/PocketIdProbe/records");
        return [.. records!.AsArray().Where(r => Text(r!["kind"]) == kind).Select(r => r!)];
    }

    private async Task<List<JsonNode>> ScimAsync(string token, string target) =>
        [.. (await RecordsAsync("scim")).Where(r => r["authorization"]?.GetValue<string>() == $"Bearer {token}"
            && Text(r["target"]).StartsWith(target, StringComparison.Ordinal))];

    private async Task<string> SignInThroughJellyfinAsync(Scenario scenario, PocketIdBrowser? browser = null)
    {
        using var own = browser is null ? new PocketIdBrowser(Lab) : null;
        browser ??= own!;
        await browser.SignInAsync(scenario.UserId);
        using var start = await Lab.Http.PostAsJsonAsync($"{ProbeUrl}/oidc/start", new
        {
            authority = Lab.PocketIdUrl,
            clientId = scenario.ClientId,
            clientSecret = scenario.ClientSecret,
            redirectUri = $"{ProbeUrl}/oidc/callback",
        });
        var address = await start.Content.ReadAsStringAsync();
        Assert.True(start.IsSuccessStatusCode, address);
        using var finish = await Lab.Http.GetAsync(await browser.AuthorizeAsync(address));
        var answer = await finish.Content.ReadAsStringAsync();
        Assert.True(finish.IsSuccessStatusCode, answer);
        return answer;
    }

    private async Task WaitForLogoutAsync(Scenario scenario, bool withSid)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            foreach (var record in await RecordsAsync("logout"))
            {
                var token = new JsonWebToken(Text(record["body"]));
                if (token.Subject != scenario.UserId || token.TryGetClaim("sid", out _) != withSid)
                {
                    continue;
                }

                var jwks = await Lab.Http.GetStringAsync(new Uri($"{Lab.PocketIdUrl}/.well-known/jwks.json"));
                var result = await JwksIdentityTokenValidator.ValidateAsync(
                    token.EncodedToken, Lab.PocketIdUrl, scenario.ClientId, jwks, "logout+jwt");
                Assert.True(result.IsValid, result.Exception?.Message);
                Assert.True(token.TryGetPayloadValue<JsonElement>("events", out var events));
                Assert.True(events.TryGetProperty(FakeOidcIssuer.LogoutEvent, out _));
                var claims = string.Join(", ", token.Claims.Select(c => c.Type).Distinct().Order());
                Evidence($"typ {token.Typ}, alg {token.Alg}, valid for {(token.ValidTo - token.IssuedAt).TotalSeconds} s, "
                    + $"claims {claims}; {Text(record["contentType"])}; signature checked against the published keys");
                return;
            }

            await Task.Delay(500);
        }

        throw new TimeoutException("Pocket ID did not send a logout token within 30 seconds.");
    }
}

/// <summary>A Pocket ID user, group and client of its own for one test, deleted afterwards.</summary>
internal sealed class Scenario : IAsyncDisposable
{
    private readonly Lab _lab;

    private Scenario(Lab lab) => _lab = lab;

    public string UserId { get; private set; } = string.Empty;

    public string GroupId { get; private set; } = string.Empty;

    public string ClientId { get; private set; } = string.Empty;

    public string ClientSecret { get; private set; } = string.Empty;

    public static async Task<Scenario> CreateAsync(Lab lab, string probeUrl)
    {
        var name = $"probe-{Guid.NewGuid().ToString("N")[..8]}";
        var user = await lab.PocketIdAsync(HttpMethod.Post, "/admin/users", new
        {
            username = name,
            email = $"{name}@example.com",
            emailVerified = true,
            firstName = "Probe",
            displayName = "Probe Example",
        });
        var group = await lab.PocketIdAsync(HttpMethod.Post, "/admin/user-groups", new { name, friendlyName = name });
        var client = await lab.PocketIdAsync(HttpMethod.Post, "/admin/clients", new
        {
            name,
            callbackURLs = new[] { $"{probeUrl}/oidc/callback" },
            backchannelLogoutURL = $"{probeUrl}/backchannel-logout",
            pkceEnabled = true,
            skipConsent = true,
            isGroupRestricted = true,
        });
        var scenario = new Scenario(lab)
        {
            UserId = user!["id"]!.GetValue<string>(),
            GroupId = group!["id"]!.GetValue<string>(),
            ClientId = client!["id"]!.GetValue<string>(),
        };
        var secret = client["createdSecret"]
            ?? await lab.PocketIdAsync(HttpMethod.Post, $"/admin/clients/{scenario.ClientId}/secrets", new { });
        scenario.ClientSecret = secret!["secret"]!.GetValue<string>();
        await lab.PocketIdAsync(HttpMethod.Put, $"/admin/user-groups/{scenario.GroupId}/users", new { userIds = new[] { scenario.UserId } });
        await lab.PocketIdAsync(HttpMethod.Put, $"/admin/clients/{scenario.ClientId}/allowed-user-groups", new { userGroupIds = new[] { scenario.GroupId } });
        return scenario;
    }

    public async ValueTask DisposeAsync()
    {
        await _lab.PocketIdAsync(HttpMethod.Delete, $"/admin/clients/{ClientId}");
        await _lab.PocketIdAsync(HttpMethod.Delete, $"/admin/user-groups/{GroupId}");
        await _lab.PocketIdAsync(HttpMethod.Delete, $"/admin/users/{UserId}");
    }
}
