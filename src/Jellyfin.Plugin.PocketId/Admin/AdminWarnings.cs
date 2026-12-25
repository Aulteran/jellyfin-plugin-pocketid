using System.Globalization;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Admin;

/// <summary>Finds what an administrator should know about. The page has a text for every kind.</summary>
/// <param name="store">The stored state.</param>
/// <param name="accounts">The accounts.</param>
/// <param name="server">Jellyfin.</param>
/// <param name="button">The login button.</param>
public sealed class AdminWarnings(StateStore store, AccountService accounts, IJellyfinServer server, LoginButton button)
{
    /// <summary>Finds the warnings.</summary>
    /// <returns>The warnings.</returns>
    /// <exception cref="StoreUnavailableException">The stored data cannot be used.</exception>
    public IReadOnlyList<WarningEntry> Find()
    {
        var state = store.Current;
        List<WarningEntry> warnings =
        [
            .. state.Links.Where(l => l.AdminKeptSince is not null).Select(l => new WarningEntry
            {
                Kind = "administratorWithoutAccess",
                UserId = l.UserId,
                Username = l.Username,
                Since = l.AdminKeptSince,
            }),
        ];
        if (state.Passwords.Mode != PasswordMode.Allow && state.Settings?.RecoveryAdminId is { } id && !accounts.IsUsableForRecovery(id))
        {
            warnings.Add(new WarningEntry { Kind = "recoveryAdministratorUnusable", UserId = id });
        }

        if (state.Settings?.RecoveryAdminId is { } recovery && server.GetSignInLimits(recovery) is { } limits)
        {
            warnings.AddRange(FindRecoveryLimits(limits).Select(l => new WarningEntry { Kind = l.Kind, UserId = recovery, Detail = l.Detail }));
        }

        warnings.AddRange(accounts.FindEnding().Select(u => new WarningEntry { Kind = "signOutPending", UserId = u }));
        warnings.AddRange(accounts.FindPasswordsPending().Select(u => new WarningEntry { Kind = "passwordSettingPending", UserId = u }));
        warnings.AddRange(accounts.FindPasswordsRefusedElsewhere().Select(u => new WarningEntry { Kind = "passwordRefusedOutsideSetting", UserId = u }));
        warnings.AddRange(accounts.FindLeftOverSetups().Select(u => new WarningEntry { Kind = "setupAccountLeftOver", UserId = u }));
        if (Compatibility.IsNewerThanTested(server.GetVersion()))
        {
            warnings.Add(new WarningEntry { Kind = "jellyfinNotTested", Detail = server.GetVersion().ToString() });
        }

        if (state.Settings is { } settings)
        {
            warnings.AddRange(FindInSetup(state, settings));
        }

        return warnings;
    }

    /// <summary>
    /// Compares the group's name in ID tokens with the friendly name that SCIM sends. They are two texts for one group, and
    /// Pocket ID proposes one from the other, so usually only spaces, signs and capitals differ.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="friendlyName">The friendly name.</param>
    /// <returns>Whether they look like the same group.</returns>
    internal static bool LooksLikeSameGroup(string name, string friendlyName) => string.Equals(
        string.Concat(name.Where(char.IsLetterOrDigit)),
        string.Concat(friendlyName.Where(char.IsLetterOrDigit)),
        StringComparison.OrdinalIgnoreCase);

    /// <summary>They may be on purpose, so nothing is refused because of them. But they matter on the day when nobody else can sign in.</summary>
    private static IEnumerable<(string Kind, string? Detail)> FindRecoveryLimits(SignInLimits limits)
    {
        if (limits.WrongPasswords is { } count)
        {
            yield return ("recoveryAdministratorLockout", count.ToString(CultureInfo.InvariantCulture));
        }

        if (!limits.HasRemoteAccess)
        {
            yield return ("recoveryAdministratorNoRemoteAccess", null);
        }

        if (limits.HasSchedule)
        {
            yield return (limits.IsOpenNow ? "recoveryAdministratorSchedule" : "recoveryAdministratorClosedNow", null);
        }
    }

    private IEnumerable<WarningEntry> FindInSetup(PocketIdState state, PocketIdSettings settings)
    {
        var oldLinks = state.Links.Count(l => l.Person.Issuer != settings.IssuerUrl);
        if (oldLinks > 0)
        {
            yield return new WarningEntry { Kind = "linkedToOtherIssuer", Detail = oldLinks.ToString(CultureInfo.InvariantCulture) };
        }

        var group = state.Scim.Groups.FirstOrDefault(g => g.Id == settings.ScimGroupId);
        if (settings.ScimGroupId is null && state.Scim.TokenHash is not null)
        {
            yield return new WarningEntry { Kind = "scimGroupNotChosen" };
        }
        else if (settings.ScimGroupId is not null && group is null && !state.Scim.Groups.IsEmpty)
        {
            yield return new WarningEntry { Kind = "scimGroupNotSent" };
        }
        else if (group is not null && !LooksLikeSameGroup(settings.GroupName, group.DisplayName))
        {
            yield return new WarningEntry { Kind = "scimGroupLooksDifferent", Detail = group.DisplayName };
        }

        var (buttonState, pointsHere) = button.Find(settings.PublicUrl);
        if (buttonState != LoginButtonState.None && !pointsHere)
        {
            yield return new WarningEntry { Kind = "loginButtonOldAddress" };
        }
    }
}
