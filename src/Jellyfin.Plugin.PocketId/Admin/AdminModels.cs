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
