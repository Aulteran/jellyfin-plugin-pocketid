namespace Jellyfin.Plugin.PocketId.State;

/// <summary>The plugin's settings. Only <see cref="SettingsRules"/> makes them, so stored settings are valid.</summary>
public sealed record PocketIdSettings
{
    /// <summary>Gets the address people open Jellyfin at, with its base path and no final slash.</summary>
    public required string PublicUrl { get; init; }

    /// <summary>Gets Pocket ID's address, with no final slash.</summary>
    public required string IssuerUrl { get; init; }

    /// <summary>Gets the OIDC client ID.</summary>
    public required string ClientId { get; init; }

    /// <summary>Gets the OIDC client secret.</summary>
    public required string ClientSecret { get; init; }

    /// <summary>Gets the Pocket ID group whose members may use Jellyfin.</summary>
    public required string GroupName { get; init; }

    /// <summary>Gets the local administrator that is never linked and can always use a password.</summary>
    public Guid? RecoveryAdminId { get; init; }

    /// <summary>
    /// Gets the Pocket ID ID of the group in <see cref="GroupName"/>, or null while it is not known. SCIM sends a
    /// group's ID and its friendly name but not the name that is in ID tokens.
    /// </summary>
    public string? ScimGroupId { get; init; }

    /// <summary>Gets the origin of <see cref="PublicUrl"/>, as browsers send it.</summary>
    internal string PublicOrigin => new Uri(PublicUrl).GetLeftPart(UriPartial.Authority);

    /// <summary>Gets the path of <see cref="PublicUrl"/>: empty, or starting with a slash.</summary>
    internal string BasePath => new Uri(PublicUrl).AbsolutePath.TrimEnd('/');

    /// <summary>Gets a value indicating whether browsers reach Jellyfin over HTTPS.</summary>
    internal bool IsHttps => PublicUrl.StartsWith("https:", StringComparison.Ordinal);

    /// <summary>Leaves the secret out, so that it cannot reach a log by accident.</summary>
    /// <returns>A short description.</returns>
    public override string ToString() => $"Pocket ID settings for {IssuerUrl}";
}
