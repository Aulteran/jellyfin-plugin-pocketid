using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Base for tests that sign in with the plugin.</summary>
public abstract class SignInTest(ITestOutputHelper output) : LabTest(output)
{
    protected const string Outside = "203.0.113.7";

    /// <summary>Gets the file that carries one session over a restart, from one round of tests to the next.</summary>
    protected string RestartFile => Path.Combine(Lab.Root, "data", "run", "before-restart.json");

    /// <summary>Creates a Pocket ID user, by default in the group that may use Jellyfin.</summary>
    protected async Task<(string Id, string Name)> CreatePersonAsync(bool inGroup = true)
    {
        var name = NewName("lab-person");
        var user = await Lab.PocketIdAsync(HttpMethod.Post, "/admin/users", new
        {
            username = name,
            email = $"{name}@example.com",
            emailVerified = true,
            firstName = "Person",
            displayName = "Person Example",
        });
        var id = Text(user!["id"]);
        if (inGroup)
        {
            await SetGroupAsync(id, member: true);
        }

        return (id, name);
    }

    /// <summary>Adds someone to the Jellyfin group or removes them, and leaves the other members alone.</summary>
    protected async Task SetGroupAsync(string userId, bool member)
    {
        var group = await Lab.PocketIdAsync(HttpMethod.Get, $"/admin/user-groups/{Lab.GroupId}");
        var members = group!["users"]!.AsArray().Select(u => Text(u!["id"])).Where(id => id != userId).ToList();
        if (member)
        {
            members.Add(userId);
        }

        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/user-groups/{Lab.GroupId}/users", new { userIds = members });
    }

    private protected async Task<JellyfinBrowser> OpenBrowserAsync(string personId, string? address = null, string basePath = "")
    {
        var browser = new JellyfinBrowser(Lab, address, basePath);
        await browser.PocketId.SignInAsync(personId);
        return browser;
    }

    protected async Task<JsonNode> GetUserAsync(string id) =>
        (await Lab.JellyfinAsync(HttpMethod.Get, $"/Users/{id}", null, await Lab.JellyfinAdminTokenAsync()))!;

    protected async Task SetPolicyAsync(string userId, string name, JsonNode value)
    {
        var policy = (await GetUserAsync(userId))["Policy"]!.DeepClone();
        policy[name] = value;
        await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/{userId}/Policy", policy, await Lab.JellyfinAdminTokenAsync());
    }

    protected async Task<JsonNode?> AdminAsync(HttpMethod method, string path, object? body = null) =>
        await Lab.JellyfinAsync(method, "/PocketId/admin/" + path, body, await Lab.JellyfinAdminTokenAsync());

    /// <summary>Sends a request and returns only its status.</summary>
    protected async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path, object? body, string? token)
    {
        try
        {
            await Lab.JellyfinAsync(method, path, body, token);
            return HttpStatusCode.OK;
        }
        catch (HttpRequestException exception) when (exception.StatusCode is { } status)
        {
            return status;
        }
    }

    protected Task<HttpStatusCode> TokenStatusAsync(string token) => StatusAsync(HttpMethod.Get, "/Users/Me", null, token);
}
