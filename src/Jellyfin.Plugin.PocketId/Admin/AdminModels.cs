using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.PocketId.Admin;

/// <summary>Whether the plugin can work.</summary>
public sealed class StatusResponse
{
    /// <summary>Gets the state of the stored data.</summary>
    [JsonPropertyName("store")]
    public required string Store { get; init; }

    /// <summary>Gets a value indicating whether settings are stored.</summary>
    [JsonPropertyName("isSetUp")]
    public required bool IsSetUp { get; init; }

    /// <summary>Gets Jellyfin's version.</summary>
    [JsonPropertyName("jellyfinVersion")]
    public required string JellyfinVersion { get; init; }

    /// <summary>Gets the newest Jellyfin version that the plugin was tested with.</summary>
    [JsonPropertyName("lastTestedVersion")]
    public required string LastTestedVersion { get; init; }

    /// <summary>Gets a value indicating whether this Jellyfin is newer than that.</summary>
    [JsonPropertyName("isNewerThanTested")]
    public required bool IsNewerThanTested { get; init; }
}

/// <summary>Settings as an administrator sends them.</summary>
public sealed class SettingsRequest
{
    /// <summary>Gets the address people open Jellyfin at.</summary>
    [JsonPropertyName("publicUrl")]
    public string? PublicUrl { get; init; }

    /// <summary>Gets Pocket ID's address.</summary>
    [JsonPropertyName("issuerUrl")]
    public string? IssuerUrl { get; init; }

    /// <summary>Gets the client ID.</summary>
    [JsonPropertyName("clientId")]
    public string? ClientId { get; init; }

    /// <summary>Gets the client secret, or null to keep the stored one.</summary>
    [JsonPropertyName("clientSecret")]
    public string? ClientSecret { get; init; }

    /// <summary>Gets the group.</summary>
    [JsonPropertyName("groupName")]
    public string? GroupName { get; init; }

    /// <summary>Gets the recovery administrator, or null to keep the stored one.</summary>
    [JsonPropertyName("recoveryAdminId")]
    public Guid? RecoveryAdminId { get; init; }

    /// <summary>Gets the group's ID in Pocket ID, empty for none, or null to keep the stored one.</summary>
    [JsonPropertyName("scimGroupId")]
    public string? ScimGroupId { get; init; }
}

/// <summary>Settings as an administrator sees them.</summary>
public sealed class SettingsResponse
{
    /// <summary>Gets the address people open Jellyfin at.</summary>
    [JsonPropertyName("publicUrl")]
    public required string? PublicUrl { get; init; }

    /// <summary>Gets Pocket ID's address.</summary>
    [JsonPropertyName("issuerUrl")]
    public required string? IssuerUrl { get; init; }

    /// <summary>Gets the client ID.</summary>
    [JsonPropertyName("clientId")]
    public required string? ClientId { get; init; }

    /// <summary>Gets a value indicating whether a client secret is stored. The secret is never returned.</summary>
    [JsonPropertyName("hasClientSecret")]
    public required bool HasClientSecret { get; init; }

    /// <summary>Gets the group.</summary>
    [JsonPropertyName("groupName")]
    public required string? GroupName { get; init; }

    /// <summary>Gets the recovery administrator.</summary>
    [JsonPropertyName("recoveryAdminId")]
    public required Guid? RecoveryAdminId { get; init; }

    /// <summary>Gets the group's ID in Pocket ID. Without it, SCIM gives nobody access.</summary>
    [JsonPropertyName("scimGroupId")]
    public required string? ScimGroupId { get; init; }

    /// <summary>Gets the callback address to enter in Pocket ID.</summary>
    [JsonPropertyName("callbackUrl")]
    public required string? CallbackUrl { get; init; }

    /// <summary>Gets the back-channel logout address to enter in Pocket ID.</summary>
    [JsonPropertyName("logoutUrl")]
    public required string? LogoutUrl { get; init; }
}

/// <summary>A Jellyfin user, for the lists on the page.</summary>
public sealed class UserEntry
{
    /// <summary>Gets the Jellyfin user ID.</summary>
    [JsonPropertyName("id")]
    public required Guid Id { get; init; }

    /// <summary>Gets the Jellyfin username.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets a value indicating whether the user is a Jellyfin administrator.</summary>
    [JsonPropertyName("isAdministrator")]
    public required bool IsAdministrator { get; init; }

    /// <summary>Gets a value indicating whether the account is disabled.</summary>
    [JsonPropertyName("isDisabled")]
    public required bool IsDisabled { get; init; }

    /// <summary>Gets a value indicating whether the account is linked.</summary>
    [JsonPropertyName("isLinked")]
    public required bool IsLinked { get; init; }

    /// <summary>Gets a value indicating whether the user can be the recovery administrator.</summary>
    [JsonPropertyName("canBeRecoveryAdmin")]
    public required bool CanBeRecoveryAdmin { get; init; }

    /// <summary>
    /// Gets a value indicating whether the user could not sign in at all if everyone's password were refused: they are
    /// not linked, and not the recovery administrator.
    /// </summary>
    [JsonPropertyName("needsPassword")]
    public required bool NeedsPassword { get; init; }
}

/// <summary>The address to test.</summary>
public sealed class ConnectionRequest
{
    /// <summary>Gets Pocket ID's address, or null for the stored one.</summary>
    [JsonPropertyName("issuerUrl")]
    public string? IssuerUrl { get; init; }
}

/// <summary>The button on Jellyfin's login page.</summary>
public sealed class LoginButtonResponse
{
    /// <summary>Gets the state: None, Current, OldAddress or Edited.</summary>
    [JsonPropertyName("state")]
    public required string State { get; init; }

    /// <summary>Gets the HTML for somebody who wants to add it by hand.</summary>
    [JsonPropertyName("html")]
    public required string Html { get; init; }
}

/// <summary>Names a Pocket ID user.</summary>
public sealed class PersonRequest
{
    /// <summary>Gets the Pocket ID user ID.</summary>
    [JsonPropertyName("subject")]
    public string? Subject { get; init; }

    /// <summary>Gets a Jellyfin username, where one is asked for.</summary>
    [JsonPropertyName("username")]
    public string? Username { get; init; }
}

/// <summary>A link.</summary>
public sealed class LinkEntry
{
    /// <summary>Gets Pocket ID's address.</summary>
    [JsonPropertyName("issuer")]
    public required string Issuer { get; init; }

    /// <summary>Gets the Pocket ID user ID.</summary>
    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    /// <summary>Gets the last known Pocket ID username.</summary>
    [JsonPropertyName("username")]
    public required string? Username { get; init; }

    /// <summary>Gets the Jellyfin user ID.</summary>
    [JsonPropertyName("userId")]
    public required Guid UserId { get; init; }

    /// <summary>Gets when the link was made.</summary>
    [JsonPropertyName("linkedAt")]
    public required DateTimeOffset LinkedAt { get; init; }

    /// <summary>Gets a value indicating whether the plugin created the account.</summary>
    [JsonPropertyName("createdByPlugin")]
    public required bool CreatedByPlugin { get; init; }

    /// <summary>Gets the person's access in Pocket ID.</summary>
    [JsonPropertyName("access")]
    public required string Access { get; init; }

    /// <summary>Gets a value indicating whether the plugin disabled the account.</summary>
    [JsonPropertyName("disabledByPlugin")]
    public required bool DisabledByPlugin { get; init; }
}

/// <summary>A person who waits for a decision.</summary>
public sealed class WaitingEntry
{
    /// <summary>Gets Pocket ID's address.</summary>
    [JsonPropertyName("issuer")]
    public required string Issuer { get; init; }

    /// <summary>Gets the Pocket ID user ID.</summary>
    [JsonPropertyName("subject")]
    public required string Subject { get; init; }

    /// <summary>Gets the Pocket ID username.</summary>
    [JsonPropertyName("username")]
    public required string? Username { get; init; }

    /// <summary>Gets why the person waits.</summary>
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    /// <summary>Gets when the person first had to wait.</summary>
    [JsonPropertyName("since")]
    public required DateTimeOffset Since { get; init; }
}

/// <summary>Something an administrator should know about.</summary>
public sealed class WarningEntry
{
    /// <summary>Gets a fixed word for the kind of warning.</summary>
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    /// <summary>Gets the Jellyfin user ID, if it is about one.</summary>
    [JsonPropertyName("userId")]
    public Guid? UserId { get; init; }

    /// <summary>Gets a number, version or group name that belongs to the warning, if any.</summary>
    [JsonPropertyName("detail")]
    public string? Detail { get; init; }

    /// <summary>Gets the last known Pocket ID username, if it is about a link.</summary>
    [JsonPropertyName("username")]
    public string? Username { get; init; }

    /// <summary>Gets since when, if that is known.</summary>
    [JsonPropertyName("since")]
    public DateTimeOffset? Since { get; init; }
}

/// <summary>Whose password is to be refused.</summary>
public sealed class PasswordsRequest
{
    /// <summary>Gets the mode: Allow, RefuseSelected or RefuseEveryone.</summary>
    [JsonPropertyName("mode")]
    public string? Mode { get; init; }

    /// <summary>Gets the Jellyfin user IDs for RefuseSelected, or null to keep the stored ones.</summary>
    [JsonPropertyName("selected")]
    public IReadOnlyList<Guid>? Selected { get; init; }
}

/// <summary>Whose password is refused.</summary>
public sealed class PasswordsResponse
{
    /// <summary>Gets the mode.</summary>
    [JsonPropertyName("mode")]
    public required string Mode { get; init; }

    /// <summary>Gets the Jellyfin user IDs for RefuseSelected. They are kept in the other modes.</summary>
    [JsonPropertyName("selected")]
    public required IReadOnlyList<Guid> Selected { get; init; }

    /// <summary>Gets the accounts that could not be changed yet. It is tried again.</summary>
    [JsonPropertyName("pending")]
    public required IReadOnlyList<Guid> Pending { get; init; }
}

/// <summary>How SCIM is doing.</summary>
public sealed class ScimResponse
{
    /// <summary>Gets a value indicating whether there is a token.</summary>
    [JsonPropertyName("isOn")]
    public required bool IsOn { get; init; }

    /// <summary>Gets the address to enter in Pocket ID.</summary>
    [JsonPropertyName("endpoint")]
    public required string? Endpoint { get; init; }

    /// <summary>Gets when the token was made.</summary>
    [JsonPropertyName("tokenCreatedAt")]
    public required DateTimeOffset? TokenCreatedAt { get; init; }

    /// <summary>Gets when Pocket ID last made a request that succeeded.</summary>
    [JsonPropertyName("lastContactAt")]
    public required DateTimeOffset? LastContactAt { get; init; }

    /// <summary>Gets a fixed word for what last went wrong.</summary>
    [JsonPropertyName("lastFailure")]
    public required string? LastFailure { get; init; }

    /// <summary>Gets when that was.</summary>
    [JsonPropertyName("lastFailureAt")]
    public required DateTimeOffset? LastFailureAt { get; init; }

    /// <summary>Gets when someone last came without the right token, since Jellyfin started.</summary>
    [JsonPropertyName("lastRefusedAt")]
    public required DateTimeOffset? LastRefusedAt { get; init; }

    /// <summary>Gets the groups Pocket ID sent, to choose from.</summary>
    [JsonPropertyName("groups")]
    public required IReadOnlyList<ScimGroupEntry> Groups { get; init; }
}

/// <summary>A group that Pocket ID sent.</summary>
public sealed class ScimGroupEntry
{
    /// <summary>Gets the ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the friendly name.</summary>
    [JsonPropertyName("displayName")]
    public required string DisplayName { get; init; }

    /// <summary>Gets a value indicating whether this is the group in the settings.</summary>
    [JsonPropertyName("isConfigured")]
    public required bool IsConfigured { get; init; }
}
