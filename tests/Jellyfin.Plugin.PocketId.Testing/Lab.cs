using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.PocketId.Testing;

/// <summary>The running localhost lab made by <c>scripts/lab.py</c>.</summary>
public sealed class Lab : IDisposable
{
    private readonly JsonNode _credentials;
    private readonly JsonNode _jellyfinUsers;

    private Lab(string root, string data, JsonNode credentials)
    {
        Root = root;
        Data = data;
        _credentials = credentials;
        var jellyfin = credentials["jellyfin"]![credentials["activeJellyfin"]!.GetValue<string>()]!;
        _jellyfinUsers = jellyfin["users"]!;
        JellyfinUrl = Localhost(jellyfin["url"]!.GetValue<string>());
        PocketIdUrl = Localhost(credentials["pocketId"]!["url"]!.GetValue<string>());
        Http = new HttpClient(CreateHandler());
    }

    /// <summary>Gets the lab folder.</summary>
    public string Root { get; }

    /// <summary>Gets the folder with the data of these two servers. Another pair may be running with its own.</summary>
    public string Data { get; }

    /// <summary>Gets Jellyfin's address, without a trailing slash.</summary>
    public string JellyfinUrl { get; }

    /// <summary>Gets the address of the proxy that puts HTTPS in front of Jellyfin, without a trailing slash.</summary>
    public string HttpsUrl => Localhost(_credentials["httpsUrl"]!.GetValue<string>());

    /// <summary>Gets or sets the path that Jellyfin's API is below, for the round with a base path.</summary>
    public string BasePath { get; set; } = string.Empty;

    /// <summary>Gets Pocket ID's address, which is also its issuer.</summary>
    public string PocketIdUrl { get; }

    /// <summary>Gets a client that ignores proxies, keeps no cookies and does not follow redirects.</summary>
    public HttpClient Http { get; }

    /// <summary>Gets the seeded OIDC client's ID.</summary>
    public string ClientId => _credentials["pocketId"]!["client"]!["id"]!.GetValue<string>();

    /// <summary>Gets the seeded OIDC client's secret.</summary>
    public string ClientSecret => _credentials["pocketId"]!["client"]!["secret"]!.GetValue<string>();

    /// <summary>Gets the ID of the group that may use Jellyfin.</summary>
    public string GroupId => _credentials["pocketId"]!["groupId"]!.GetValue<string>();

    /// <summary>Opens the lab named by the POCKETID_LAB environment variable.</summary>
    /// <returns>The lab.</returns>
    /// <exception cref="InvalidOperationException">The lab is not set up. Lab tests fail instead of being skipped.</exception>
    public static Lab Open()
    {
        var root = Environment.GetEnvironmentVariable("POCKETID_LAB");
        var name = Environment.GetEnvironmentVariable("POCKETID_LAB_DATA") ?? "data";
        var data = string.IsNullOrEmpty(root) || name != Path.GetFileName(name) ? null : Path.Combine(root, name);
        var file = data is null ? null : Path.Combine(data, "credentials.json");
        if (!File.Exists(file))
        {
            throw new InvalidOperationException(
                "These tests need the running lab. Use `python3 scripts/lab.py verify`; see docs/TESTING.md.");
        }

        return new Lab(root!, data!, JsonNode.Parse(File.ReadAllText(file))!);
    }

    /// <summary>Gets a seeded Pocket ID user's ID.</summary>
    /// <param name="key">admin, alice, bob or outsider.</param>
    /// <returns>The user ID.</returns>
    public string PocketIdUser(string key) => _credentials["pocketId"]!["users"]![key]!.GetValue<string>();

    /// <summary>Calls Pocket ID's admin API and requires success.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path below <c>/api</c>.</param>
    /// <param name="body">The body, if any: an object to send as JSON, or finished content.</param>
    /// <returns>The JSON answer, or null when it is empty.</returns>
    public Task<JsonNode?> PocketIdAsync(HttpMethod method, string path, object? body = null) =>
        SendAsync(method, $"{PocketIdUrl}/api{path}", body, "X-API-Key", _credentials["pocketId"]!["apiKey"]!.GetValue<string>());

    /// <summary>Signs in to Jellyfin with a password.</summary>
    /// <param name="name">The username.</param>
    /// <param name="password">The password.</param>
    /// <returns>The raw response.</returns>
    public async Task<HttpResponseMessage> JellyfinLoginAsync(string name, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{JellyfinUrl}{BasePath}/Users/AuthenticateByName")
        {
            Content = JsonContent.Create(new Dictionary<string, string> { ["Username"] = name, ["Pw"] = password }),
        };
        request.Headers.TryAddWithoutValidation("Authorization", JellyfinHeader(null));
        return await Http.SendAsync(request);
    }

    /// <summary>Gets a seeded Jellyfin user.</summary>
    /// <param name="key">admin, recovery, viewer or local.</param>
    /// <returns>The user.</returns>
    public (string Name, string Password, string Id) JellyfinUser(string key)
    {
        var user = _jellyfinUsers[key]!;
        return (user["name"]!.GetValue<string>(), user["password"]!.GetValue<string>(), user["id"]!.GetValue<string>());
    }

    /// <summary>Signs in as the recovery administrator, whose password works in every password mode.</summary>
    /// <returns>An access token.</returns>
    public async Task<string> JellyfinAdminTokenAsync()
    {
        var admin = JellyfinUser("recovery");
        using var response = await JellyfinLoginAsync(admin.Name, admin.Password);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!["AccessToken"]!.GetValue<string>();
    }

    /// <summary>Calls Jellyfin's API and requires success.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path.</param>
    /// <param name="body">The body, if any: an object to send as JSON, or finished content.</param>
    /// <param name="token">The access token, if any.</param>
    /// <returns>The JSON answer, or null when it is empty.</returns>
    public Task<JsonNode?> JellyfinAsync(HttpMethod method, string path, object? body = null, string? token = null) =>
        SendAsync(method, JellyfinUrl + BasePath + path, body, "Authorization", JellyfinHeader(token));

    /// <inheritdoc />
    public void Dispose() => Http.Dispose();

    internal static SocketsHttpHandler CreateHandler() =>
        new() { UseProxy = false, AllowAutoRedirect = false, UseCookies = false };

    private static string JellyfinHeader(string? token) =>
        "MediaBrowser Client=\"PocketIdLabTests\", Device=\"Tests\", DeviceId=\"pocketid-lab-tests\", Version=\"1\""
        + (token is null ? string.Empty : $", Token=\"{token}\"");

    private static string Localhost(string url) =>
        new Uri(url).Host == "localhost" ? url : throw new InvalidOperationException("Lab tests only talk to localhost.");

    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, object? body, string header, string value)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation(header, value);
        if (body is not null)
        {
            request.Content = body as HttpContent ?? JsonContent.Create(body);
        }

        using var response = await Http.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{method} {url} returned {(int)response.StatusCode}: {content}", null, response.StatusCode);
        }

        try
        {
            return content.Length == 0 ? null : JsonNode.Parse(content);
        }
        catch (JsonException)
        {
            return JsonValue.Create(content);
        }
    }
}
