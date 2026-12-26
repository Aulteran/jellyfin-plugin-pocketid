using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.AspNetCore.WebUtilities;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>
/// One person's browser at Jellyfin and at Pocket ID. It does what the plugin's page does. Every
/// secret it sees is written down in the lab, so that <see cref="LogTests"/> can look for it in the logs.
/// </summary>
internal sealed partial class JellyfinBrowser : IDisposable
{
    private readonly Lab _lab;
    private readonly string _publicUrl;
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;

    /// <param name="lab">The lab.</param>
    /// <param name="address">Where the browser seems to be, or null for this computer.</param>
    /// <param name="publicUrl">The address people use, or null for the lab's plain one.</param>
    public JellyfinBrowser(Lab lab, string? address = null, string? publicUrl = null)
    {
        _lab = lab;
        _publicUrl = publicUrl ?? lab.JellyfinUrl;
        PocketId = new PocketIdBrowser(lab);
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, CookieContainer = _cookies };
        if (_publicUrl.StartsWith("https:", StringComparison.Ordinal))
        {
            // Trusts the lab's own certificate and no other, in this browser only.
            var expected = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(lab.Data, "run", "https.crt")).Thumbprint;
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate is X509Certificate2 shown && shown.Thumbprint == expected;
        }

        _http = new HttpClient(handler);
        if (address is not null)
        {
            _http.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        }
    }

    public PocketIdBrowser PocketId { get; }

    /// <summary>Gets every cookie as the server sent it, with its attributes.</summary>
    public List<string> SetCookies { get; } = [];

    public string DeviceId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Says that this is the WebView of the Android app, which has no passkeys.</summary>
    public void BeAndroidApp() => _http.DefaultRequestHeaders.TryAddWithoutValidation(
        "User-Agent",
        "Mozilla/5.0 (Linux; Android 14; Pixel 8; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/131.0 Mobile Safari/537.36");

    /// <summary>Says that this is the view of Jellyfin's app for iPhone and iPad, which sets no User-Agent of its own.</summary>
    public void BeAppleApp() => BeAgent(
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148");

    /// <summary>Says which browser this is.</summary>
    public void BeAgent(string agent) => _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", agent);

    /// <summary>Opens a page of the plugin and follows nothing.</summary>
    public async Task<(HttpStatusCode Status, string Body)> OpenAsync(string address)
    {
        using var response = await _http.GetAsync(new Uri(address));
        RememberCookies(response);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Sends JSON, as the scripts of the plugin's pages do.</summary>
    public async Task<(HttpStatusCode Status, JsonNode Body)> PostAsync(string path, object body, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _publicUrl + path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", origin ?? Origin);
        using var response = await _http.SendAsync(request);
        RememberCookies(response);
        var content = await response.Content.ReadAsStringAsync();
        var answer = response.Content.Headers.ContentType?.MediaType == "application/json" ? JsonNode.Parse(content)! : JsonValue.Create(content);
        if (answer is JsonObject values)
        {
            Remember(values["ticket"]?.GetValue<string>());
            Remember(values["accessToken"]?.GetValue<string>());
        }

        return (response.StatusCode, answer);
    }

    private string Origin => new Uri(_publicUrl).GetLeftPart(UriPartial.Authority);

    // Some tests sign in many people at once. Without this, one line could overwrite another.
    private static readonly Lock SecretsLock = new();

    private static string SecretsFile(Lab lab) => Path.Combine(lab.Data, "run", "secrets-seen.json");

    public static List<string> SecretsSeen(Lab lab) =>
        [.. File.ReadAllLines(SecretsFile(lab)).Select(l => JsonSerializer.Deserialize<string>(l)!).Distinct()];

    public void Remember(string? secret)
    {
        if (!string.IsNullOrEmpty(secret))
        {
            lock (SecretsLock)
            {
                File.AppendAllLines(SecretsFile(_lab), [JsonSerializer.Serialize(secret)]);
            }
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        PocketId.Dispose();
    }

    /// <summary>Goes to Pocket ID and back, and returns the page the plugin answers with.</summary>
    public async Task<(HttpStatusCode Status, string Body)> GoAsync(string query = "")
    {
        return await GoToAsync($"{_publicUrl}/PocketId/start{query}");
    }

    /// <summary>The same from a whole address, such as the link that an app shows.</summary>
    public async Task<(HttpStatusCode Status, string Body)> GoToAsync(string address)
    {
        using var start = await _http.GetAsync(new Uri(address));
        Assert.True(start.StatusCode == HttpStatusCode.Redirect, await start.Content.ReadAsStringAsync());
        RememberCookies(start);
        var authorize = start.Headers.Location!;
        var callback = await PocketId.AuthorizeAsync(authorize.AbsoluteUri);
        Assert.StartsWith(_publicUrl + "/PocketId/callback?", callback.AbsoluteUri, StringComparison.Ordinal);
        foreach (var (name, value) in QueryHelpers.ParseQuery(authorize.Query).Concat(QueryHelpers.ParseQuery(callback.Query)))
        {
            if (name is "state" or "nonce" or "code" or "code_challenge")
            {
                Remember(value);
            }
        }

        using var response = await _http.GetAsync(callback);
        RememberCookies(response);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Sends the ticket on a page, as its script does, for a link with the Jellyfin password that was typed in.</summary>
    public async Task<(HttpStatusCode Status, JsonNode Body)> CompleteAsync(string page, string? origin = null, string? password = null)
    {
        return await CompleteTicketAsync(TicketPattern().Match(page).Groups[1].Value, origin, password);
    }

    /// <summary>The same with a ticket that did not come on a page.</summary>
    public async Task<(HttpStatusCode Status, JsonNode Body)> CompleteTicketAsync(string ticket, string? origin = null, string? password = null)
    {
        Remember(ticket);
        Remember(password);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_publicUrl}/PocketId/complete")
        {
            Content = JsonContent.Create(new { ticket, deviceId = DeviceId, deviceName = "Firefox", password }),
        };
        request.Headers.Add("Origin", origin ?? Origin);
        using var response = await _http.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
        {
            return (response.StatusCode, JsonValue.Create(content));
        }

        var body = JsonNode.Parse(content)!;
        Remember(body["accessToken"]?.GetValue<string>());
        return (response.StatusCode, body);
    }

    /// <summary>Signs in and requires success.</summary>
    public async Task<(string UserId, string Token)> SignInAsync(string query = "")
    {
        var (status, page) = await GoAsync(query);
        Assert.True(status == HttpStatusCode.OK, page);
        var (completed, body) = await CompleteAsync(page);
        Assert.True(completed == HttpStatusCode.OK, body.ToJsonString());
        return (body["userId"]!.GetValue<string>(), body["accessToken"]!.GetValue<string>());
    }

    /// <summary>Asks to link the account whose access token this is, and leaves the cookie in this browser.</summary>
    public async Task<string> BeginLinkAsync(string token)
    {
        Remember(token);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_publicUrl}/PocketId/link") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("Origin", Origin);
        request.Headers.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{token}\"");
        using var response = await _http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        RememberCookies(response);
        return JsonNode.Parse(body)!["startUrl"]!.GetValue<string>();
    }

    private void RememberCookies(HttpResponseMessage response)
    {
        SetCookies.AddRange(response.Headers.TryGetValues("Set-Cookie", out var values) ? values : []);
        foreach (Cookie cookie in _cookies.GetAllCookies())
        {
            Remember(cookie.Value);
        }
    }

    [GeneratedRegex("data-ticket=\"([0-9a-f]{64})\"")]
    private static partial Regex TicketPattern();
}
