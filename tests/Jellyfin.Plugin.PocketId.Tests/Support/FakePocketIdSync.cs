using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>A person in the fake Pocket ID.</summary>
internal sealed record SyncUser(string Id, string Username)
{
    public string FirstName { get; init; } = "First";

    public string LastName { get; init; } = "Last";

    public string? Email { get; init; } = "person@example.com";

    public bool Disabled { get; init; }

    public string[] Groups { get; init; } = [PluginHost.GroupId];
}

/// <summary>
/// Syncs the way Pocket ID 3.4.0 does: reads both lists, sends every difference, then deletes everyone it does not
/// know. Written from its described behaviour; the lab tests use the real one.
/// </summary>
internal sealed class FakePocketIdSync(PluginHost host, string token) : IDisposable
{
    private const string Core = "urn:ietf:params:scim:schemas:core:2.0:";
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });

    /// <summary>Gets the people, by ID.</summary>
    public Dictionary<string, SyncUser> Users { get; } = [];

    /// <summary>Gets the groups' friendly names, by ID.</summary>
    public Dictionary<string, string> Groups { get; } = new() { [PluginHost.GroupId] = "Family" };

    /// <summary>Gets or sets the groups the client is restricted to, or null for none.</summary>
    public HashSet<string>? Allowed { get; set; } = [PluginHost.GroupId];

    /// <summary>Gets or sets a value indicating whether Pocket ID leaves groups out.</summary>
    public bool SkipGroups { get; set; }

    public string Token { get; set; } = token;

    /// <summary>Gets or sets what runs before each request, given its number in the sync.</summary>
    public Func<int, Task>? BeforeRequest { get; set; }

    public void Dispose() => _http.Dispose();

    public void Add(SyncUser user) => Users[user.Id] = user;

    /// <summary>Runs one sync and returns every change that was sent, with the status of the answer.</summary>
    public async Task<List<string>> SyncAsync()
    {
        var sent = new List<string>();
        var count = 0;
        // Pocket ID takes a copy of its own data first.
        var users = Users.Values.Where(u => Allowed is null || u.Groups.Any(Allowed.Contains)).ToList();
        var groups = Groups.Where(g => Allowed is null || Allowed.Contains(g.Key)).ToList();
        var remoteUsers = await ListAsync("Users");
        var remoteGroups = SkipGroups ? [] : await ListAsync("Groups");
        foreach (var user in users)
        {
            var remote = remoteUsers.Find(r => Text(r, "externalId") == user.Id);
            var payload = UserPayload(user, remote);
            if (remote is null)
            {
                var (status, body) = await SendChangeAsync(HttpMethod.Post, "Users", payload);
                if (status is HttpStatusCode.OK or HttpStatusCode.Created)
                {
                    payload["id"] = Text(body!, "id");
                    remoteUsers.Add(payload);
                }
            }
            else if (!SameUser(remote, payload))
            {
                await SendChangeAsync(HttpMethod.Put, "Users/" + Text(remote, "id"), payload);
            }
        }

        foreach (var gone in remoteUsers.Where(r => users.All(u => u.Id != Text(r, "externalId"))).ToList())
        {
            await SendChangeAsync(HttpMethod.Delete, "Users/" + Text(gone, "id"), null);
        }

        if (SkipGroups)
        {
            return sent;
        }

        foreach (var (id, name) in groups)
        {
            var members = users.Where(u => u.Groups.Contains(id))
                .Select(u => remoteUsers.Find(r => Text(r, "externalId") == u.Id)).OfType<JsonNode>().Select(r => Text(r, "id")!);
            var payload = GroupPayload(id, name, members);
            var remote = remoteGroups.Find(r => Text(r, "externalId") == id);
            if (remote is null)
            {
                await SendChangeAsync(HttpMethod.Post, "Groups", payload);
            }
            else if (Text(remote, "displayName") != name || !Members(remote).SequenceEqual(Members(payload)))
            {
                await SendChangeAsync(HttpMethod.Put, "Groups/" + Text(remote, "id"), payload);
            }
        }

        foreach (var gone in remoteGroups.Where(r => groups.All(g => g.Key != Text(r, "externalId"))))
        {
            await SendChangeAsync(HttpMethod.Delete, "Groups/" + Text(gone, "id"), null);
        }

        return sent;

        async Task<List<JsonNode>> ListAsync(string type)
        {
            await StepAsync();
            var (status, body) = await SendAsync(HttpMethod.Get, type + "?count=1000&startIndex=1", null);
            Assert.True(status == HttpStatusCode.OK, $"{type}: {status}");
            return [.. body!["Resources"]!.AsArray().Select(r => r!.DeepClone())];
        }

        async Task<(HttpStatusCode Status, JsonNode? Body)> SendChangeAsync(HttpMethod method, string path, JsonNode? body)
        {
            await StepAsync();
            var answer = await SendAsync(method, path, body);
            sent.Add($"{method} {path} {(int)answer.Status}");
            return answer;
        }

        Task StepAsync() => BeforeRequest?.Invoke(++count) ?? Task.CompletedTask;
    }

    public static JsonObject UserPayload(SyncUser user, JsonNode? remote = null)
    {
        var payload = new JsonObject
        {
            ["schemas"] = new JsonArray(Core + "User"),
            ["externalId"] = user.Id,
            ["userName"] = user.Username,
            ["name"] = new JsonObject { ["givenName"] = user.FirstName, ["familyName"] = user.LastName },
            ["displayName"] = $"{user.FirstName} {user.LastName}",
            ["active"] = !user.Disabled,
        };
        if (user.Email is not null)
        {
            payload["emails"] = new JsonArray(new JsonObject { ["value"] = user.Email, ["type"] = "work", ["primary"] = true });
        }

        // Someone who is only switched off keeps the data that the other side has.
        foreach (var name in user.Disabled && remote is not null ? new[] { "userName", "name", "displayName", "emails" } : [])
        {
            payload[name] = remote![name]?.DeepClone();
        }

        return payload;
    }

    public static JsonObject GroupPayload(string id, string name, IEnumerable<string> members) => new()
    {
        ["schemas"] = new JsonArray(Core + "Group"),
        ["externalId"] = id,
        ["displayName"] = name,
        ["members"] = new JsonArray([.. members.Select(m => new JsonObject { ["value"] = m })]),
    };

    public async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path, JsonNode? body)
    {
        using var response = await SendRawAsync(method, path, body?.ToJsonString());
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    public async Task<HttpResponseMessage> SendRawAsync(
        HttpMethod method, string path, string? body, string? authorization = null, string contentType = "application/scim+json")
    {
        using var request = new HttpRequestMessage(method, $"{host.PublicUrl}/PocketId/scim/v2/{path}");
        request.Headers.Add("Accept", "application/scim+json");
        authorization ??= "Bearer " + Token;
        if (authorization.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        if (body is not null)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            // Otherwise the connection may be closed while a body that is too large is still being sent.
            request.Headers.ExpectContinue = body.Length > 10_000;
        }

        return await _http.SendAsync(request);
    }

    private static bool SameUser(JsonNode one, JsonNode two) =>
        Text(one, "userName") == Text(two, "userName") && Text(one, "displayName") == Text(two, "displayName")
        && Text(one["name"], "givenName") == Text(two["name"], "givenName")
        && Text(one["name"], "familyName") == Text(two["name"], "familyName")
        && (bool?)one["active"] == (bool?)two["active"] && Emails(one).SequenceEqual(Emails(two));

    private static IEnumerable<string> Emails(JsonNode user) =>
        (user["emails"] as JsonArray ?? []).Select(e => $"{Text(e, "value")} {(bool?)e!["primary"] ?? false}");

    private static IEnumerable<string> Members(JsonNode group) =>
        group["members"]!.AsArray().Select(m => Text(m, "value")!).Order(StringComparer.Ordinal);

    private static string? Text(JsonNode? parent, string name) => (string?)parent?[name];
}
