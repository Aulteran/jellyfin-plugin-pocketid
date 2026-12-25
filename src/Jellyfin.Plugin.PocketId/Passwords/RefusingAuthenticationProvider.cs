using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Cryptography;

namespace Jellyfin.Plugin.PocketId.Passwords;

/// <summary>
/// The authentication provider of an account whose password is refused. Every way to use a password in Jellyfin asks
/// the account's provider; Quick Connect and Pocket ID sign-in do not.
/// </summary>
/// <remarks>
/// Jellyfin stores the full name of this class with the account: never rename or move it. And it runs while Jellyfin holds
/// a lock on the user, so it must not use <see cref="Accounts.AccountService"/>, which waits for that lock.
/// </remarks>
/// <param name="crypto">Jellyfin's password hashing.</param>
public sealed class RefusingAuthenticationProvider(ICryptoProvider crypto) : IAuthenticationProvider, IRequiresResolvedUser
{
    /// <summary>What Jellyfin stores with the account.</summary>
    public const string Id = "Jellyfin.Plugin.PocketId.Passwords.RefusingAuthenticationProvider";

    /// <summary>The provider with which Jellyfin creates every account: the one that checks Jellyfin's own passwords.</summary>
    public const string JellyfinId = "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider";

    /// <inheritdoc />
    public string Name => "Pocket ID (password refused)";

    /// <summary>Gets a value indicating whether Jellyfin may use this. If not, it would count refused passwords as wrong ones.</summary>
    public bool IsEnabled => true;

    /// <inheritdoc />
    public Task<ProviderAuthenticationResult> Authenticate(string username, string password) => throw NotMine();

    /// <inheritdoc />
    public Task<ProviderAuthenticationResult> Authenticate(string username, string password, User? resolvedUser)
    {
        // For an unknown name, or an account without a provider, Jellyfin asks all of them in turn. This must then look
        // like any provider that does not know the user, or the others would not be asked.
        if (!string.Equals(resolvedUser?.AuthenticationProviderId, Id, StringComparison.OrdinalIgnoreCase))
        {
            throw NotMine();
        }

        // Not an AuthenticationException. Jellyfin counts those, and disables the account after too many: an old app
        // that keeps sending a saved password would lock its owner out. There is nothing to guess here.
        throw new SecurityException("Passwords are refused for this account.");
    }

    /// <summary>
    /// Stores a new password, which works once passwords are allowed again. Removing it is refused: Jellyfin accepts an
    /// empty password for an account without one.
    /// </summary>
    /// <param name="user">The user, saved by Jellyfin afterwards.</param>
    /// <param name="newPassword">The new password.</param>
    /// <returns>A task.</returns>
    public Task ChangePassword(User user, string newPassword)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrEmpty(newPassword))
        {
            throw new ArgumentException("The password cannot be removed while passwords are refused.", nameof(newPassword));
        }

        user.Password = crypto.CreatePasswordHash(newPassword).ToString();
        return Task.CompletedTask;
    }

    private static AuthenticationException NotMine() => new("Invalid username or password.");
}
