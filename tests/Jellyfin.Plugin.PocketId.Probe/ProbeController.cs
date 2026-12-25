using System.Collections.Concurrent;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PocketId.Probe;

/// <summary>Unprotected endpoints that show what reaches a plugin controller inside Jellyfin.</summary>
[ApiController]
[Route("PocketIdProbe")]
public sealed class ProbeController : ControllerBase
{
    private const string ScimJson = "application/scim+json";
    private static readonly ConcurrentDictionary<string, (OidcClient Client, AuthorizeState State)> SignIns = new();
    private static readonly ConcurrentDictionary<string, JsonObject> Resources = new();

    /// <summary>Returns everything the probe received.</summary>
    /// <returns>The records.</returns>
    [HttpGet("records")]
    public IActionResult Records() => new JsonResult(ProbeRecords.All, JsonSerializerOptions.Web);

    /// <summary>Echoes the Authorization header of an anonymous request.</summary>
    /// <returns>The header.</returns>
    [HttpGet("bearer")]
    [AllowAnonymous]
    public IActionResult Bearer() => Content(Request.Headers.Authorization.ToString(), "text/plain");

    /// <summary>The control: the same request on an endpoint that asks for a Jellyfin sign-in.</summary>
    /// <returns>Only reached with a Jellyfin token.</returns>
    [HttpGet("protected")]
    [Authorize]
    public IActionResult Protected() => NoContent();

    /// <summary>Lists stored SCIM resources.</summary>
    /// <param name="type">Users or Groups.</param>
    /// <returns>A SCIM list.</returns>
    [HttpGet("scim/v2/{type}")]
    public IActionResult List(string type)
    {
        Record(null);
        var found = Resources.Where(r => r.Key.StartsWith(type + "/", StringComparison.Ordinal))
            .Select(r => r.Value.DeepClone()).ToArray();
        return Scim(200, new JsonObject
        {
            ["schemas"] = new JsonArray("urn:ietf:params:scim:api:messages:2.0:ListResponse"),
            ["totalResults"] = found.Length,
            ["startIndex"] = 1,
            ["itemsPerPage"] = found.Length,
            ["Resources"] = new JsonArray(found),
        });
    }

    /// <summary>Creates a SCIM resource from a body bound by MVC.</summary>
    /// <param name="type">Users or Groups.</param>
    /// <param name="body">The resource.</param>
    /// <returns>The resource with an ID.</returns>
    [HttpPost("scim/v2/{type}")]
    public IActionResult Create(string type, [FromBody] JsonObject body) =>
        Store(201, type, Guid.NewGuid().ToString(), body);

    /// <summary>Replaces a SCIM resource.</summary>
    /// <param name="type">Users or Groups.</param>
    /// <param name="id">The resource ID.</param>
    /// <param name="body">The resource.</param>
    /// <returns>The resource.</returns>
    [HttpPut("scim/v2/{type}/{id}")]
    public IActionResult Replace(string type, string id, [FromBody] JsonObject body) => Store(200, type, id, body);

    /// <summary>Deletes a SCIM resource.</summary>
    /// <param name="type">Users or Groups.</param>
    /// <param name="id">The resource ID.</param>
    /// <returns>Nothing.</returns>
    [HttpDelete("scim/v2/{type}/{id}")]
    public IActionResult Delete(string type, string id)
    {
        Record(null);
        Resources.TryRemove($"{type}/{id}", out _);
        return NoContent();
    }

    /// <summary>Receives a back-channel logout token.</summary>
    /// <param name="logoutToken">The token.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("backchannel-logout")]
    public IActionResult Logout([FromForm(Name = "logout_token")] string logoutToken)
    {
        ProbeRecords.Add("logout", Target, Request.Headers.Authorization, Request.ContentType, logoutToken);
        return NoContent();
    }

    /// <summary>Starts a real sign-in with the libraries as loaded by Jellyfin.</summary>
    /// <param name="settings">The Pocket ID client to use.</param>
    /// <returns>Where to send the browser.</returns>
    [HttpPost("oidc/start")]
    public async Task<IActionResult> Start([FromBody] ProbeOidcSettings settings)
    {
        var client = new OidcClient(new OidcClientOptions
        {
            Authority = settings.Authority,
            ClientId = settings.ClientId,
            ClientSecret = settings.ClientSecret,
            RedirectUri = settings.RedirectUri,
            Scope = "openid profile",
            LoadProfile = false,
            IdentityTokenValidator = new JwksIdentityTokenValidator(),
        });
        var state = await client.PrepareLoginAsync();
        if (state.IsError)
        {
            return Problem(state.Error);
        }

        SignIns[state.State] = (client, state);
        return Content(state.StartUrl, "text/plain");
    }

    /// <summary>Finishes the sign-in: exchanges the code and checks the ID token's signature.</summary>
    /// <param name="state">The sign-in state.</param>
    /// <returns>The user ID.</returns>
    [HttpGet("oidc/callback")]
    public async Task<IActionResult> Callback([FromQuery] string state)
    {
        if (!SignIns.TryRemove(state, out var signIn))
        {
            return BadRequest();
        }

        var result = await signIn.Client.ProcessResponseAsync(Request.QueryString.Value, signIn.State);
        return result.IsError
            ? Problem(result.Error)
            : Content(result.User.FindFirst("sub")!.Value, "text/plain");
    }

    /// <summary>Lists loaded assemblies that matter for version conflicts.</summary>
    /// <returns>Name, version, load context and whether the file is in the probe's folder.</returns>
    [HttpGet("assemblies")]
    public IActionResult Assemblies()
    {
        var own = AssemblyLoadContext.GetLoadContext(typeof(ProbeController).Assembly)!;
        var folder = Path.GetDirectoryName(typeof(ProbeController).Assembly.Location)!;
        var bcl = typeof(Microsoft.Extensions.Logging.ILoggerFactory).Assembly;
        var libraries = own.Assemblies.Append(bcl).Select(a => new
        {
            name = a.GetName().Name,
            version = a.GetName().Version!.ToString(),
            fromPluginFolder = Path.GetDirectoryName(a.Location) == folder,
            context = AssemblyLoadContext.GetLoadContext(a) == own ? "plugin" : "server",
        });
        return new JsonResult(libraries, JsonSerializerOptions.Web);
    }

    private string Target => $"{Request.Method} {Request.Path}";

    private static ContentResult Scim(int status, JsonNode body) =>
        new() { StatusCode = status, ContentType = ScimJson, Content = body.ToJsonString() };

    private ContentResult Store(int status, string type, string id, JsonObject body)
    {
        Record(body.ToJsonString());
        body["id"] = id;
        Resources[$"{type}/{id}"] = body;
        return Scim(status, body);
    }

    private void Record(string? body) =>
        ProbeRecords.Add("scim", Target, Request.Headers.Authorization, Request.ContentType, body);
}

/// <summary>A Pocket ID client for the probe's own sign-in.</summary>
/// <param name="Authority">The issuer.</param>
/// <param name="ClientId">The client ID.</param>
/// <param name="ClientSecret">The client secret.</param>
/// <param name="RedirectUri">The probe's callback address.</param>
public sealed record ProbeOidcSettings(string Authority, string ClientId, string ClientSecret, string RedirectUri);
