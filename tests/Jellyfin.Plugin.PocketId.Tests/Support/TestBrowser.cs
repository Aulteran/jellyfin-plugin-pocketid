using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>A browser with its own cookies that does what the plugin's page does.</summary>
internal sealed partial class TestBrowser : IDisposable
{
    private readonly PluginHost _host;
    private readonly HttpClient _http;

    public TestBrowser(PluginHost host)
    {
        _host = host;
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, CookieContainer = Cookies });
    }

    public CookieContainer Cookies { get; } = new();

    /// <summary>Gets the headers that go with every request, to say what and where this browser is.</summary>
    public System.Net.Http.Headers.HttpRequestHeaders Headers => _http.DefaultRequestHeaders;

    public Cookie? TicketCookie => Cookies.GetCookies(new Uri(_host.PublicUrl))["PocketId"];

    public void Dispose() => _http.Dispose();

    public Task<HttpResponseMessage> GetAsync(string address) => _http.GetAsync(new Uri(address));

    /// <summary>Starts a sign-in and returns the address at the issuer.</summary>
    public async Task<string> StartAsync(string query = "")
    {
        using var response = await GetAsync($"{_host.PublicUrl}/PocketId/start{query}");
        Assert.True(response.StatusCode == HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync());
        return response.Headers.Location!.AbsoluteUri;
    }

    /// <summary>Signs in at the issuer and returns the callback address, without opening it.</summary>
    public async Task<string> AuthorizeAsync(string query = "")
    {
        using var response = await GetAsync(await StartAsync(query));
        return response.Headers.Location!.AbsoluteUri;
    }

    /// <summary>Opens the callback address and returns the ticket on the page.</summary>
    public async Task<string> GetTicketAsync(string callback)
    {
        using var response = await GetAsync(callback);
        var page = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, page);
        return TicketPattern().Match(page).Groups[1].Value;
    }

    public Task<HttpResponseMessage> CompleteAsync(
        string? ticket, string? origin = null, string deviceId = "device-1", string? password = null) => PostAsync(
        "/PocketId/complete", new { ticket, deviceId, deviceName = "Firefox", password }, null, origin ?? _host.PublicUrl);

    public async Task<HttpResponseMessage> PostAsync(string path, object? body, string? token, string? origin) =>
        await SendAsync(HttpMethod.Post, path, body, token, origin);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, string? token, string? origin = null)
    {
        using var request = new HttpRequestMessage(method, _host.PublicUrl + path);
        if (body is not null)
        {
            request.Content = body as HttpContent ?? JsonContent.Create(body);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (token is not null)
        {
            request.Headers.Add("X-Emby-Token", token);
        }

        return await _http.SendAsync(request);
    }

    /// <summary>Signs in completely and returns the answer that holds the session.</summary>
    public async Task<JsonNode> SignInAsync(string query = "")
    {
        using var response = await CompleteAsync(await GetTicketAsync(await AuthorizeAsync(query)));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonNode.Parse(body)!;
    }

    [GeneratedRegex("data-ticket=\"([0-9a-f]{64})\"")]
    private static partial Regex TicketPattern();
}
