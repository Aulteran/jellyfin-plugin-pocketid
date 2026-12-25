using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Base for tests that sign in with the plugin.</summary>
public abstract class SignInTest(ITestOutputHelper output) : LabTest(output)
{
    protected const string Outside = "203.0.113.7";

    /// <summary>A PNG file of 8 by 8 green pixels.</summary>
    protected const string Green = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEUlEQVR42mOQWyCHFTEMLQkAfgM3AcWMNBIAAAAASUVORK5CYII=";

    /// <summary>Gets the file that carries one session over a restart, from one round of tests to the next.</summary>
    protected string RestartFile => Path.Combine(Lab.Data, "run", "before-restart.json");

    /// <summary>Gets the file that carries sessions of an unlinked account from the round without the plugin to the next.</summary>
    protected string EndingFile => Path.Combine(Lab.Data, "run", "ending.json");

    /// <summary>Finds the plugin's stored state.</summary>
    protected string StateFile() => Assert.Single(Directory.GetFiles(
        Lab.Data, "state.json", new EnumerationOptions { RecurseSubdirectories = true }));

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

    private protected async Task<JellyfinBrowser> OpenBrowserAsync(string personId, string? address = null, string? publicUrl = null)
    {
        var browser = new JellyfinBrowser(Lab, address, publicUrl);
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

    /// <summary>Changes the address people use. Leaves the client secret out, so this also shows that the stored one is kept.</summary>
    protected async Task SetPublicUrlAsync(string url)
    {
        var settings = (await AdminAsync(HttpMethod.Get, "settings"))!.DeepClone().AsObject();
        settings.Remove("hasClientSecret");
        settings["publicUrl"] = url;
        await AdminAsync(HttpMethod.Put, "settings", settings);
    }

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

    /// <summary>Signs a TV in with Quick Connect: it shows a code, and someone who is signed in confirms it.</summary>
    /// <param name="token">The token of whoever confirms.</param>
    /// <param name="between">What happens after that and before the TV asks for its token.</param>
    protected async Task<string> QuickConnectAsync(string token, Func<Task>? between = null)
    {
        var television = NewName("lab-tv");
        var started = await SendAsync(HttpMethod.Post, "/QuickConnect/Initiate", null);
        var code = Text(started["Code"]);
        await Lab.JellyfinAsync(HttpMethod.Post, $"/QuickConnect/Authorize?code={code}", null, token);
        await (between?.Invoke() ?? Task.CompletedTask);
        var session = await SendAsync(
            HttpMethod.Post, "/Users/AuthenticateWithQuickConnect", new { Secret = Text(started["Secret"]) });
        return Text(session["AccessToken"]);

        async Task<JsonNode> SendAsync(HttpMethod method, string path, object? body)
        {
            using var request = new HttpRequestMessage(method, Lab.JellyfinUrl + path);
            request.Headers.TryAddWithoutValidation(
                "Authorization", $"MediaBrowser Client=\"Lab TV\", Device=\"TV\", DeviceId=\"{television}\", Version=\"1\"");
            request.Content = body is null ? null : JsonContent.Create(body);
            using var response = await Lab.Http.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {content}");
            return JsonNode.Parse(content)!;
        }
    }

    /// <summary>Signs in with a password as an app of its own, so that no other session ends.</summary>
    /// <returns>The status, and the token if it worked.</returns>
    protected async Task<(HttpStatusCode Status, string? Token)> PasswordAsync(string name, string password, string app = "Lab app")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Lab.JellyfinUrl}/Users/AuthenticateByName")
        {
            Content = JsonContent.Create(new Dictionary<string, string> { ["Username"] = name, ["Pw"] = password }),
        };
        request.Headers.TryAddWithoutValidation(
            "Authorization", $"MediaBrowser Client=\"{app}\", Device=\"Lab\", DeviceId=\"{NewName("lab-app")}\", Version=\"1\"");
        using var response = await Lab.Http.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, response.IsSuccessStatusCode ? Text(JsonNode.Parse(content)!["AccessToken"]) : null);
    }

    /// <summary>Opens a web socket, as Jellyfin's web client does, and waits for the first message.</summary>
    /// <returns>A task that ends when the server closes it, or fails after 30 seconds.</returns>
    protected async Task<Task> OpenSocketAsync(string token, string deviceId)
    {
        // Not in the address, which Jellyfin writes to its log here.
        var socket = new ClientWebSocket();
        var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        socket.Options.Proxy = null;
        socket.Options.SetRequestHeader(
            "Authorization", $"MediaBrowser Token=\"{token}\", Client=\"Lab\", Device=\"Lab\", DeviceId=\"{deviceId}\", Version=\"1\"");
        var first = new TaskCompletionSource();
        try
        {
            await socket.ConnectAsync(new Uri($"{Lab.JellyfinUrl.Replace("http:", "ws:", StringComparison.Ordinal)}/socket"), limit.Token);
        }
        catch
        {
            socket.Dispose();
            limit.Dispose();
            throw;
        }

        var closed = ReadAsync();
        await first.Task.WaitAsync(limit.Token);
        return closed;

        async Task ReadAsync()
        {
            using (limit)
            using (socket)
            {
                var buffer = new byte[4096];
                try
                {
                    while ((await socket.ReceiveAsync(buffer, limit.Token)).MessageType != WebSocketMessageType.Close)
                    {
                        first.TrySetResult();
                    }
                }
                catch (WebSocketException)
                {
                    // Jellyfin drops the connection.
                }
            }
        }
    }

    /// <summary>Uploads a picture as Jellyfin's own profile page does.</summary>
    protected async Task UploadPictureAsync(string userId, string picture, string token)
    {
        using var body = new ByteArrayContent(Encoding.ASCII.GetBytes(picture));
        body.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        await Lab.JellyfinAsync(HttpMethod.Post, $"/UserImage?userId={userId}", body, token);
    }

    /// <summary>Waits until a token has stopped working and returns how long that took.</summary>
    protected async Task<TimeSpan> WaitForEndAsync(string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (await TokenStatusAsync(token) != HttpStatusCode.Unauthorized)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "The session is still there after 20 seconds.");
            await Task.Delay(50);
        }

        return watch.Elapsed;
    }
}
