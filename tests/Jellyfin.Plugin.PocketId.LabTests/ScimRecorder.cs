using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>One request of the real Pocket ID and the plugin's answer.</summary>
public sealed record ScimExchange(string Method, string Path, string ContentType, string Accept, JsonNode? Body, int Status, JsonNode? Answer);

/// <summary>
/// The address given to Pocket ID as its SCIM endpoint. It passes every request on to Jellyfin and writes down
/// what was asked and answered, so a test can say exactly what a sync sent.
/// </summary>
internal sealed class ScimRecorder : IAsyncDisposable
{
    private readonly Lab _lab;
    private readonly WebApplication _app;
    private readonly Lock _lock = new();
    private List<ScimExchange> _seen = [];

    private ScimRecorder(Lab lab, string address)
    {
        _lab = lab;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(address);
        _app = builder.Build();
        _app.Run(ForwardAsync);
    }

    /// <summary>Gets the address for Pocket ID.</summary>
    public string Endpoint { get; private set; } = string.Empty;

    /// <summary>Gets or sets which answers get lost on the way back, although Jellyfin has done the work.</summary>
    public Func<HttpRequest, bool> Lose { get; set; } = _ => false;

    public static async Task<ScimRecorder> StartAsync(Lab lab)
    {
        ScimRecorder recorder = null!;
        var address = await LocalPort.StartAsync(url =>
        {
            recorder = new ScimRecorder(lab, url);
            return recorder._app.StartAsync();
        });
        recorder.Endpoint = address + "/scim/v2";
        return recorder;
    }

    /// <summary>Returns everything since the last call.</summary>
    public List<ScimExchange> Take()
    {
        lock (_lock)
        {
            var seen = _seen;
            _seen = [];
            return seen;
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private async Task ForwardAsync(HttpContext context)
    {
        var request = context.Request;
        using var content = new MemoryStream();
        await request.Body.CopyToAsync(content);
        var path = request.Path + request.QueryString.ToString();
        using var forwarded = new HttpRequestMessage(new HttpMethod(request.Method), $"{_lab.JellyfinUrl}/PocketId{path}");
        forwarded.Headers.TryAddWithoutValidation("Authorization", request.Headers.Authorization.ToString());
        forwarded.Headers.TryAddWithoutValidation("Accept", request.Headers.Accept.ToString());
        if (content.Length > 0)
        {
            forwarded.Content = new ByteArrayContent(content.ToArray());
            forwarded.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(request.ContentType!);
        }

        using var response = await _lab.Http.SendAsync(forwarded);
        var answer = await response.Content.ReadAsByteArrayAsync();
        lock (_lock)
        {
            _seen.Add(new ScimExchange(
                request.Method, path["/scim/v2".Length..], request.ContentType ?? string.Empty, request.Headers.Accept.ToString(),
                Parse(content.ToArray()), (int)response.StatusCode, Parse(answer)));
        }

        if (Lose(request))
        {
            context.Response.StatusCode = (int)HttpStatusCode.BadGateway;
            return;
        }

        context.Response.StatusCode = (int)response.StatusCode;
        if (answer.Length > 0)
        {
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
            await context.Response.Body.WriteAsync(answer);
        }
    }

    private static JsonNode? Parse(byte[] content) => content.Length == 0 ? null : JsonNode.Parse(content);
}
