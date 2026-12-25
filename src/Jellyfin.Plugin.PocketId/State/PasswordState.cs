using System.Collections.Immutable;

namespace Jellyfin.Plugin.PocketId.State;

/// <summary>Who may use a Jellyfin password. The recovery administrator always may.</summary>
public enum PasswordMode
{
    /// <summary>Everyone, as without the plugin.</summary>
    Allow,

    /// <summary>Everyone but the selected people.</summary>
    RefuseSelected,

    /// <summary>Nobody but the recovery administrator.</summary>
    RefuseEveryone,
}

/// <summary>The password setting, and what is needed to undo it.</summary>
public sealed record PasswordState
{
    /// <summary>Gets the state in which nothing is refused.</summary>
    public static PasswordState Empty { get; } = new() { Mode = PasswordMode.Allow, Selected = [], Refused = [] };

    /// <summary>Gets the mode.</summary>
    public required PasswordMode Mode { get; init; }

    /// <summary>Gets the Jellyfin users that <see cref="PasswordMode.RefuseSelected"/> is about. Kept in the other modes.</summary>
    public required ImmutableArray<Guid> Selected { get; init; }

    /// <summary>Gets what the accounts had before. Saved before an account is changed and removed after it is changed back.</summary>
    public required ImmutableArray<RefusedAccount> Refused { get; init; }

    /// <summary>Finds what an account had before.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>The record, or null.</returns>
    public RefusedAccount? RecordOf(Guid userId) => Refused.FirstOrDefault(r => r.UserId == userId);
}

/// <summary>What an account had before its password was refused.</summary>
public sealed record RefusedAccount
{
    /// <summary>Gets the Jellyfin user ID.</summary>
    public required Guid UserId { get; init; }

    /// <summary>Gets the authentication provider to give back, exactly as Jellyfin had it.</summary>
    public required string PreviousProviderId { get; init; }

    /// <summary>
    /// Gets a value indicating whether the account had no password when it was refused, so that Jellyfin accepted an
    /// empty one. Only such an account may come back without a password.
    /// </summary>
    public required bool HadNoPassword { get; init; }
}
