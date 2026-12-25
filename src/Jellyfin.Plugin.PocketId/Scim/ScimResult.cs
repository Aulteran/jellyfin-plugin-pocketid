using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PocketId.Scim;

/// <summary>
/// A SCIM answer. It writes its own JSON, because Jellyfin's settings for JSON change property names.
/// </summary>
/// <param name="status">The HTTP status.</param>
/// <param name="body">The JSON, or null for none.</param>
/// <param name="location">The address of a new resource, or null.</param>
public sealed class ScimResult(int status, JsonObject? body = null, string? location = null) : IActionResult
{
    private const string ErrorSchema = "urn:ietf:params:scim:api:messages:2.0:Error";

    // The answer is never part of a page, so letters need not be escaped.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Makes an error.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="scimType">SCIM's word for it, or null.</param>
    /// <param name="detail">What is wrong.</param>
    /// <returns>The answer.</returns>
    public static ScimResult Error(int status, string? scimType, string detail)
    {
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(ErrorSchema),
            ["status"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (scimType is not null)
        {
            body["scimType"] = scimType;
        }

        body["detail"] = detail;
        return new ScimResult(status, body);
    }

    /// <inheritdoc />
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        response.StatusCode = status;
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        if (status == StatusCodes.Status401Unauthorized)
        {
            response.Headers.WWWAuthenticate = "Bearer";
        }

        if (location is not null)
        {
            response.Headers.Location = location;
        }

        if (body is null)
        {
            return;
        }

        var content = JsonSerializer.SerializeToUtf8Bytes(body, Json);
        response.ContentType = ScimParser.ContentType + "; charset=utf-8";
        response.ContentLength = content.Length;
        await response.Body.WriteAsync(content, context.HttpContext.RequestAborted).ConfigureAwait(false);
    }
}
