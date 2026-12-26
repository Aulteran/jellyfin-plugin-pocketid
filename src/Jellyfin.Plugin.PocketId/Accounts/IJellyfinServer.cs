using System.Net;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>A Jellyfin user as the plugin sees it.</summary>
/// <param name="Id">The user ID.</param>
/// <param name="Name">The username.</param>
/// <param name="IsAdministrator">Whether the user is an administrator.</param>
/// <param name="IsDisabled">Whether the account is disabled.</param>
/// <param name="HasPassword">Whether a password is stored. Without one, Jellyfin accepts an empty password.</param>
/// <param name="PasswordProviderId">The authentication provider.</param>
public sealed record JellyfinUser(
    Guid Id, string Name, bool IsAdministrator, bool IsDisabled, bool HasPassword, string PasswordProviderId);

/// <summary>The browser a session belongs to.</summary>
/// <param name="DeviceId">The web client's device ID.</param>
/// <param name="DeviceName">The browser's name.</param>
/// <param name="Address">The client's address as Jellyfin resolved it.</param>
public sealed record ClientDevice(string DeviceId, string DeviceName, IPAddress Address);

/// <summary>A new Jellyfin session.</summary>
/// <param name="ServerId">Jellyfin's server ID.</param>
/// <param name="AccessToken">The access token.</param>
public sealed record NewSession(string ServerId, string AccessToken)
{
    /// <summary>Leaves the token out.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(NewSession);
}

/// <summary>What Jellyfin checks at each sign-in besides the password. Each can shut an account out that is otherwise in order.</summary>
/// <param name="WrongPasswords">After how many wrong passwords Jellyfin disables the account, or null for never.</param>
/// <param name="HasRemoteAccess">Whether the user may connect from outside the local network.</param>
/// <param name="HasSchedule">Whether there are hours at which the user may not sign in.</param>
/// <param name="IsOpenNow">Whether the hour is right now.</param>
public sealed record SignInLimits(int? WrongPasswords, bool HasRemoteAccess, bool HasSchedule, bool IsOpenNow);

/// <summary>Why Jellyfin does not let a user in.</summary>
public enum SignInRefusal
{
    /// <summary>The account is disabled.</summary>
    AccountDisabled,

    /// <summary>The user may not connect from outside the local network.</summary>
    RemoteAccess,

    /// <summary>The user's access schedule does not allow this hour.</summary>
    Schedule,

    /// <summary>The user has too many sessions, or may not use this device.</summary>
    SessionNotAllowed,

    /// <summary>The account's authentication provider refuses every password.</summary>
    Password,
}

/// <summary>Jellyfin did not start the session.</summary>
/// <param name="refusal">Why.</param>
public sealed class SignInRefusedException(SignInRefusal refusal) : Exception($"Jellyfin refused the session: {refusal}.")
{
    /// <summary>Gets why.</summary>
    public SignInRefusal Refusal { get; } = refusal;
}

/// <summary>The few things the plugin does to Jellyfin. Small, so that tests can stop it at any step.</summary>
public interface IJellyfinServer
{
    /// <summary>Finds a user by ID.</summary>
    /// <param name="id">The user ID.</param>
    /// <returns>The user, or null.</returns>
    JellyfinUser? Find(Guid id);

    /// <summary>Finds a user by name the way Jellyfin compares names, without regard to case.</summary>
    /// <param name="name">The username.</param>
    /// <returns>The user, or null.</returns>
    JellyfinUser? FindByName(string name);

    /// <summary>Gets all users.</summary>
    /// <returns>The users.</returns>
    IReadOnlyList<JellyfinUser> GetUsers();

    /// <summary>Changes who checks a user's password, and nothing else.</summary>
    /// <param name="id">The user ID.</param>
    /// <param name="providerId">The authentication provider.</param>
    /// <param name="needsPassword">Whether to store a random password in the same step if there is none.</param>
    /// <returns>A task.</returns>
    Task SetPasswordProviderAsync(Guid id, string providerId, bool needsPassword);

    /// <summary>Creates a user that is closed from the first moment: disabled, with a random password and all libraries.</summary>
    /// <param name="name">The username.</param>
    /// <returns>The user ID.</returns>
    Task<Guid> CreateAsync(string name);

    /// <summary>In one step, closes an unfinished account as <see cref="CreateAsync"/> does, whatever happened to it.</summary>
    /// <param name="id">The user ID.</param>
    /// <returns>A task.</returns>
    Task SecureNewAccountAsync(Guid id);

    /// <summary>Renames a user.</summary>
    /// <param name="user">The user.</param>
    /// <param name="name">The new name.</param>
    /// <returns>A task.</returns>
    Task RenameAsync(JellyfinUser user, string name);

    /// <summary>Enables or disables an account and changes nothing else.</summary>
    /// <param name="id">The user ID.</param>
    /// <param name="disabled">Whether to disable it.</param>
    /// <returns>What <see cref="GetDisabledVersion"/> was right after the change, or null if it was so already.</returns>
    Task<uint?> SetDisabledAsync(Guid id, bool disabled);

    /// <summary>
    /// Gets a number that Jellyfin counts up whenever the "disabled" setting is written: by the plugin only when it
    /// changes, and by one each time an administrator saves the user's settings. Enabling and disabling an
    /// account by hand therefore adds at least two.
    /// </summary>
    /// <param name="id">The user ID.</param>
    /// <returns>The number.</returns>
    uint GetDisabledVersion(Guid id);

    /// <summary>Makes the checks that Jellyfin makes for a password but not in <c>AuthenticateDirect</c>.</summary>
    /// <param name="id">The user ID.</param>
    /// <param name="address">The client's address.</param>
    /// <returns>Why the user may not sign in, or null.</returns>
    SignInRefusal? CheckSignIn(Guid id, IPAddress address);

    /// <summary>Gets what else can keep a user from signing in.</summary>
    /// <param name="id">The user ID.</param>
    /// <returns>The limits, or null if there is no such user.</returns>
    SignInLimits? GetSignInLimits(Guid id);

    /// <summary>Says whether Jellyfin has an enabled authentication provider with this name.</summary>
    /// <param name="id">The authentication provider.</param>
    /// <returns>Whether it can check passwords.</returns>
    bool HasPasswordProvider(string id);

    /// <summary>
    /// Has Jellyfin check a user's password, as at its own login but without a session. A wrong one counts and is reported as
    /// there, and can disable the account.
    /// </summary>
    /// <param name="id">The user ID.</param>
    /// <param name="password">The password.</param>
    /// <param name="device">The browser.</param>
    /// <returns>Whether it is right.</returns>
    /// <exception cref="SignInRefusedException">Jellyfin does not let the user in, whatever the password.</exception>
    Task<bool> CheckPasswordAsync(Guid id, string password, ClientDevice device);

    /// <summary>Starts a session.</summary>
    /// <param name="id">The user ID.</param>
    /// <param name="device">The browser.</param>
    /// <returns>The session.</returns>
    /// <exception cref="SignInRefusedException">Jellyfin does not allow the session.</exception>
    Task<NewSession> StartSessionAsync(Guid id, ClientDevice device);

    /// <summary>Checks whether a session's access token still works.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="tokenHash">The token's hash, from <see cref="Secrets.Hash"/>.</param>
    /// <returns>Whether the session exists.</returns>
    bool SessionExists(Guid userId, string tokenHash);

    /// <summary>Ends a session, if it exists.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="tokenHash">The token's hash.</param>
    /// <returns>A task.</returns>
    Task EndSessionAsync(Guid userId, string tokenHash);

    /// <summary>Ends all sessions of a user, also those started with a password or in an app.</summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>A task.</returns>
    Task EndAllSessionsAsync(Guid userId);

    /// <summary>Lists the sessions of a user that have an access token.</summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>The tokens' hashes, from <see cref="Secrets.Hash"/>.</returns>
    IReadOnlyList<string> GetSessions(Guid userId);

    /// <summary>Says whether a user has any session.</summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>Whether there is one.</returns>
    bool HasSessions(Guid userId);

    /// <summary>Gets the folder where Jellyfin keeps the pictures of its users.</summary>
    string PictureFolder { get; }

    /// <summary>Gets the file of a user's picture.</summary>
    /// <param name="userId">The user ID.</param>
    /// <returns>The path, or null if the user has no picture.</returns>
    string? GetPicture(Guid userId);

    /// <summary>Makes a file the user's picture, unless somebody has changed it meanwhile. The file of the old one stays.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="old">The path of the picture that is replaced, or null if there is none.</param>
    /// <param name="path">The path of the file.</param>
    /// <returns>A task.</returns>
    Task SetPictureAsync(Guid userId, string? old, string path);

    /// <summary>Gets the version of the running server.</summary>
    /// <returns>The version.</returns>
    Version GetVersion();

    /// <summary>Gets Jellyfin's login disclaimer and custom stylesheet.</summary>
    /// <returns>The disclaimer and custom CSS, each null when unset.</returns>
    (string? Text, string? Css) GetLoginBranding();

    /// <summary>Saves Jellyfin's login disclaimer and custom stylesheet together.</summary>
    /// <param name="text">The disclaimer, or null for none.</param>
    /// <param name="css">The custom CSS, or null for none.</param>
    void SetLoginBranding(string? text, string? css);
}
