using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>One logout token of the real Pocket ID and the plugin's answer.</summary>
internal sealed record LogoutExchange(JsonWebToken Token, string Raw, int Status, DateTimeOffset At)
{
    public bool HasSession => Token.TryGetClaim("sid", out _);
}

/// <summary>Stands between Pocket ID and the plugin's logout address, passes everything on and writes it down.</summary>
internal sealed class LogoutRecorder : IAsyncDisposable
{
    private readonly Lab _lab;
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<LogoutExchange> _seen = new();
    private string _address = string.Empty;

    private LogoutRecorder(Lab lab, string address)
    {
        _lab = lab;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(address);
        _app = builder.Build();
        _app.Run(ForwardAsync);
    }

    /// <summary>Gets or sets whose tokens to write down. Those of others only pass through: they can come late.</summary>
    public string Person { get; set; } = string.Empty;

    /// <summary>Gets or sets how many of the person's requests are to fail before they reach the plugin.</summary>
    public int FailNext { get; set; }

    public static async Task<LogoutRecorder> StartAsync(Lab lab)
    {
        LogoutRecorder recorder = null!;
        var address = await LocalPort.StartAsync(url =>
        {
            recorder = new LogoutRecorder(lab, url);
            return recorder._app.StartAsync();
        });
        recorder._address = address;
        await recorder.SetAddressAsync(address);
        return recorder;
    }

    public async ValueTask DisposeAsync()
    {
        await SetAddressAsync($"{_lab.JellyfinUrl}/PocketId/backchannel-logout");
        await _app.DisposeAsync();
    }

    /// <summary>Waits until something has come.</summary>
    public async Task WaitAsync()
    {
        for (var i = 0; _seen.IsEmpty && i < 100; i++)
        {
            await Task.Delay(100);
        }
    }

    /// <summary>Waits until nothing has come for a while, and returns everything since the last call.</summary>
    public async Task<List<LogoutExchange>> TakeAsync()
    {
        await WaitAsync();
        await Task.Delay(1000);
        List<LogoutExchange> all = [];
        while (_seen.TryDequeue(out var one))
        {
            all.Add(one);
        }

        return all;
    }

    private async Task SetAddressAsync(string address)
    {
        var client = (await _lab.PocketIdAsync(HttpMethod.Get, $"/admin/clients/{_lab.ClientId}"))!.DeepClone();
        client["backchannelLogoutURL"] = address;
        await _lab.PocketIdAsync(HttpMethod.Put, $"/admin/clients/{_lab.ClientId}", client);
    }

    private async Task ForwardAsync(HttpContext context)
    {
        var form = await context.Request.ReadFormAsync();
        var raw = form["logout_token"].ToString();
        using (var browser = new JellyfinBrowser(_lab))
        {
            browser.Remember(raw);
        }

        var token = new JsonWebToken(raw);
        var isMeant = token.Subject == Person;
        var status = StatusCodes.Status503ServiceUnavailable;
        if (isMeant && FailNext > 0)
        {
            FailNext--;
        }
        else
        {
            using var content = new FormUrlEncodedContent([new("logout_token", raw)]);
            using var response = await _lab.Http.PostAsync(new Uri($"{_lab.JellyfinUrl}/PocketId/backchannel-logout"), content);
            status = (int)response.StatusCode;
        }

        if (isMeant)
        {
            _seen.Enqueue(new LogoutExchange(token, raw, status, DateTimeOffset.UtcNow));
        }

        context.Response.StatusCode = status;
    }
}
