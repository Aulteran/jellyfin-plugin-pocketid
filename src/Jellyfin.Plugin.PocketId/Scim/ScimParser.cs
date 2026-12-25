using System.Collections.Immutable;
using System.Text.Json;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.PocketId.Scim;

/// <summary>A person as they arrived.</summary>
/// <param name="ExternalId">The Pocket ID user ID.</param>
/// <param name="Active">Whether they are enabled in Pocket ID.</param>
/// <param name="Data">The resource without <c>id</c> and <c>meta</c>.</param>
public sealed record ReceivedUser(string ExternalId, bool Active, JsonElement Data);

/// <summary>A group as it arrived.</summary>
/// <param name="ExternalId">The Pocket ID group ID.</param>
/// <param name="DisplayName">The friendly name.</param>
/// <param name="Members">The members' IDs, each once.</param>
public sealed record ReceivedGroup(string ExternalId, string DisplayName, ImmutableArray<string> Members);

/// <summary>
/// Reads SCIM bodies strictly. A list that Pocket ID cannot read stops every later sync, so nothing gets
/// in that it could not read back, and nothing that decides about access is ever guessed.
/// </summary>
public static class ScimParser
{
    /// <summary>The content type of SCIM.</summary>
    public const string ContentType = "application/scim+json";

    /// <summary>The largest user. Pocket ID stops reading a list at 64 MB.</summary>
    public const int UserLimit = 16 * 1024;

    /// <summary>The largest group, which is enough for about 80,000 members.</summary>
    public const int GroupLimit = 4 * 1024 * 1024;

    private const string UserSchema = "urn:ietf:params:scim:schemas:core:2.0:User";
    private const string GroupSchema = "urn:ietf:params:scim:schemas:core:2.0:Group";

    // Pocket ID refuses a whole list if one user in it has more.
    private const int MaxEmails = 10;

    private static readonly JsonDocumentOptions Json = new() { MaxDepth = 16, AllowDuplicateProperties = false };

    /// <summary>Reads a user.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The user.</returns>
    /// <exception cref="ScimException">The body is not a valid user.</exception>
    public static Task<ReceivedUser> ReadUserAsync(HttpRequest request) => ReadAsync(request, root =>
    {
        RequireSchema(root, UserSchema);
        var externalId = RequireId(root);
        if (OptionalString(root, "userName") is not { Length: > 0 })
        {
            throw ScimException.Invalid("userName is required.");
        }

        OptionalString(root, "displayName");
        if (Optional(root, "name", JsonValueKind.Object) is { } name)
        {
            OptionalString(name, "givenName");
            OptionalString(name, "familyName");
        }

        if (Optional(root, "emails", JsonValueKind.Array) is { } emails)
        {
            if (emails.GetArrayLength() > MaxEmails)
            {
                throw ScimException.Invalid("There are too many emails.");
            }

            foreach (var email in emails.EnumerateArray())
            {
                if (email.ValueKind != JsonValueKind.Object || OptionalString(email, "value") is null)
                {
                    throw ScimException.Invalid("Every email needs a value.");
                }

                OptionalString(email, "type");
                OptionalBoolean(email, "primary");
            }
        }

        // Without it, guessing "true" could give access to someone who is disabled.
        var active = OptionalBoolean(root, "active") ?? throw ScimException.Invalid("active is required.");
        var data = root.EnumerateObject().Where(p => p.Name is not ("id" or "meta")).ToDictionary(p => p.Name, p => p.Value);
        return new ReceivedUser(externalId, active, JsonSerializer.SerializeToElement(data));
    });

    /// <summary>Reads a group.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The group.</returns>
    /// <exception cref="ScimException">The body is not a valid group.</exception>
    public static Task<ReceivedGroup> ReadGroupAsync(HttpRequest request) => ReadAsync(request, root =>
    {
        RequireSchema(root, GroupSchema);
        var externalId = RequireId(root);
        var displayName = OptionalString(root, "displayName") ?? throw ScimException.Invalid("displayName is required.");
        // Without it, guessing "nobody" would take access away from everyone.
        var members = Optional(root, "members", JsonValueKind.Array) ?? throw ScimException.Invalid("members is required.");
        return new ReceivedGroup(externalId, displayName, [.. members.EnumerateArray().Select(member =>
            member.ValueKind == JsonValueKind.Object && OptionalString(member, "value") is { } value && SettingsRules.IsResourceId(value)
                ? value
                : throw ScimException.Invalid("Every member needs a valid value.")).Distinct(StringComparer.Ordinal)]);
    });

    private static async Task<T> ReadAsync<T>(HttpRequest request, Func<JsonElement, T> read)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !(type.MediaType.Equals(ContentType, StringComparison.OrdinalIgnoreCase)
                || type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            || !(type.Charset.Length == 0 || type.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ScimException(415, null, "The content type must be application/scim+json.");
        }

        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, Json, request.HttpContext.RequestAborted)
                .ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? read(document.RootElement)
                : throw ScimException.Invalid("The body must be an object.");
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new ScimException(413, null, "The body is too large.");
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            // Also text with half a surrogate pair, which is valid JSON and not valid text.
            throw new ScimException(400, "invalidSyntax", "The body is not valid JSON.");
        }
    }

    private static void RequireSchema(JsonElement root, string schema)
    {
        if (Optional(root, "schemas", JsonValueKind.Array) is not { } schemas
            || !schemas.EnumerateArray().Any(s => s.ValueKind == JsonValueKind.String && s.ValueEquals(schema)))
        {
            throw ScimException.Invalid("schemas does not name the schema of this resource.");
        }
    }

    private static string RequireId(JsonElement root) =>
        OptionalString(root, "externalId") is { } id && SettingsRules.IsResourceId(id)
            ? id
            : throw ScimException.Invalid("externalId is required and must be a Pocket ID ID.");

    private static string? OptionalString(JsonElement parent, string name) =>
        Optional(parent, name, JsonValueKind.String)?.GetString();

    private static bool? OptionalBoolean(JsonElement parent, string name) =>
        !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null ? null
        : value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean()
        : throw ScimException.Invalid($"{name} has the wrong type.");

    private static JsonElement? Optional(JsonElement parent, string name, JsonValueKind kind) =>
        !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null ? null
        : value.ValueKind == kind ? value
        : throw ScimException.Invalid($"{name} has the wrong type.");
}
