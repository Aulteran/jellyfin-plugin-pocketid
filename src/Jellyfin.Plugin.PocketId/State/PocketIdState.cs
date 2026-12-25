using System.Collections.Immutable;

namespace Jellyfin.Plugin.PocketId.State;

/// <summary>Everything the plugin remembers. It is one file, so that rules across its parts hold after a crash.</summary>
public sealed record PocketIdState
{
    /// <summary>The only file format this version reads and writes.</summary>
    public const int CurrentSchemaVersion = 4;

    /// <summary>Gets the state before anything has been set up.</summary>
    public static PocketIdState Empty { get; } = new()
    {
        SchemaVersion = CurrentSchemaVersion,
        Settings = null,
        Links = [],
        Setups = [],
        Waiting = [],
        Sessions = [],
        Scim = ScimState.Empty,
        Passwords = PasswordState.Empty,
        Pictures = [],
    };

    /// <summary>Gets the file format.</summary>
    public required int SchemaVersion { get; init; }

    /// <summary>Gets the settings, or null before the first setup.</summary>
    public required PocketIdSettings? Settings { get; init; }

    /// <summary>Gets the links between people and Jellyfin users.</summary>
    public required ImmutableArray<AccountLink> Links { get; init; }

    /// <summary>Gets the accounts whose creation has begun and has not finished.</summary>
    public required ImmutableArray<AccountSetup> Setups { get; init; }

    /// <summary>Gets the people who need an administrator's decision.</summary>
    public required ImmutableArray<WaitingAccount> Waiting { get; init; }

    /// <summary>Gets the Jellyfin sessions started from Pocket ID.</summary>
    public required ImmutableArray<LinkedSession> Sessions { get; init; }

    /// <summary>Gets what Pocket ID sent over SCIM.</summary>
    public required ScimState Scim { get; init; }

    /// <summary>Gets who may use a Jellyfin password.</summary>
    public required PasswordState Passwords { get; init; }

    /// <summary>Gets the pictures that the plugin gave to accounts.</summary>
    public required ImmutableArray<PluginPicture> Pictures { get; init; }

    /// <summary>
    /// Gets the Jellyfin users whose link was removed and whose sessions have not all ended yet. Files from before this was
    /// here have none.
    /// </summary>
    public ImmutableArray<Guid> Ending { get; init; } = [];

    /// <summary>Finds the link of a person.</summary>
    /// <param name="person">The person.</param>
    /// <returns>The link, or null.</returns>
    public AccountLink? LinkOf(PersonKey person) => Links.FirstOrDefault(l => l.Person == person);

    /// <summary>Finds the link of a Jellyfin user.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>The link, or null.</returns>
    public AccountLink? LinkOf(Guid userId) => Links.FirstOrDefault(l => l.UserId == userId);

    /// <summary>Adds a link or replaces the person's existing one.</summary>
    /// <param name="link">The link.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithLink(AccountLink link) =>
        this with { Links = Links.RemoveAll(l => l.Person == link.Person).Add(link) };

    /// <summary>
    /// Removes a person's link and the records that depend on it. In the same step it notes that the sessions of the account
    /// have to end, so that no way of removing a link can forget them.
    /// </summary>
    /// <param name="person">The person.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithoutLink(PersonKey person) => LinkOf(person) is not { } link ? this : this with
    {
        Links = Links.Remove(link),
        Sessions = Sessions.RemoveAll(s => s.Person == person),
        Pictures = Pictures.RemoveAll(p => p.UserId == link.UserId),
        Ending = Ending.Remove(link.UserId).Add(link.UserId),
    };

    /// <summary>Records the picture that an account got.</summary>
    /// <param name="picture">The record.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithPicture(PluginPicture picture) =>
        this with { Pictures = Pictures.RemoveAll(p => p.UserId == picture.UserId).Add(picture) };

    /// <summary>Adds or replaces a person's unfinished account.</summary>
    /// <param name="setup">The unfinished account.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithSetup(AccountSetup setup) =>
        this with { Setups = Setups.RemoveAll(s => s.Person == setup.Person).Add(setup) };

    /// <summary>Removes a person's unfinished account.</summary>
    /// <param name="person">The person.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithoutSetup(PersonKey person) =>
        this with { Setups = Setups.RemoveAll(s => s.Person == person) };

    /// <summary>Adds a waiting person or replaces the existing entry.</summary>
    /// <param name="waiting">The waiting person.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithWaiting(WaitingAccount waiting) =>
        this with { Waiting = Waiting.RemoveAll(w => w.Person == waiting.Person).Add(waiting) };

    /// <summary>Removes a waiting person.</summary>
    /// <param name="person">The person.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithoutWaiting(PersonKey person) =>
        this with { Waiting = Waiting.RemoveAll(w => w.Person == person) };

    /// <summary>Checks whether a person's account is still being created.</summary>
    /// <param name="person">The person.</param>
    /// <returns>Whether the account is unfinished.</returns>
    public bool IsUnfinished(PersonKey person) => Setups.Any(s => s.Person == person);

    /// <summary>Finds what Pocket ID sent about a person.</summary>
    /// <param name="person">The person.</param>
    /// <returns>The SCIM user, or null.</returns>
    public ScimUser? ScimUserOf(PersonKey person) => Scim.Users.FirstOrDefault(u => u.Person == person);

    /// <summary>Adds or replaces what Pocket ID sent about a person.</summary>
    /// <param name="user">The SCIM user.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithScimUser(ScimUser user) =>
        this with { Scim = Scim with { Users = Scim.Users.RemoveAll(u => u.Person == user.Person).Add(user) } };

    /// <summary>Forgets what Pocket ID sent about a person.</summary>
    /// <param name="person">The person.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithoutScimUser(PersonKey person) =>
        this with { Scim = Scim with { Users = Scim.Users.RemoveAll(u => u.Person == person) } };

    /// <summary>
    /// Says whether an account's password has to be refused. The recovery administrator's never is, whatever else
    /// is stored.
    /// </summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>Whether to refuse it.</returns>
    public bool RefusesPasswordOf(Guid userId) => userId != Settings?.RecoveryAdminId && Passwords.Mode switch
    {
        PasswordMode.Allow => false,
        PasswordMode.RefuseSelected => Passwords.Selected.Contains(userId),
        _ => true,
    };

    /// <summary>Adds or replaces what an account had before its password was refused.</summary>
    /// <param name="account">The record.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithRefused(RefusedAccount account) => this with
    {
        Passwords = Passwords with { Refused = Passwords.Refused.RemoveAll(r => r.UserId == account.UserId).Add(account) },
    };

    /// <summary>Forgets what an account had before.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithoutRefused(Guid userId) => this with
    {
        Passwords = Passwords with { Refused = Passwords.Refused.RemoveAll(r => r.UserId == userId) },
    };

    /// <summary>
    /// Records that Pocket ID has just confirmed a person's access in an ID token. Without this, SCIM
    /// would answer Pocket ID with something older, and Pocket ID would not notice the difference.
    /// </summary>
    /// <param name="person">The person.</param>
    /// <returns>The new state.</returns>
    public PocketIdState WithConfirmedAccess(PersonKey person) =>
        ScimUserOf(person) is { } user && (!user.Active || !user.InGroup)
            ? WithScimUser(user with { Active = true, InGroup = true })
            : this;

    /// <summary>Finds a broken rule. Such a state is never saved, and a file that holds one is damaged.</summary>
    /// <returns>The broken rule, or null.</returns>
    public string? FindBrokenRule()
    {
        if (Links.Any(l => l.UserId == Guid.Empty || !l.Person.IsValid))
        {
            return "a link is incomplete";
        }

        if (Links.DistinctBy(l => l.Person).Count() != Links.Length)
        {
            return "a person has two links";
        }

        if (Links.DistinctBy(l => l.UserId).Count() != Links.Length)
        {
            return "a Jellyfin user has two links";
        }

        if (Setups.DistinctBy(s => s.Person).Count() != Setups.Length
            || Waiting.DistinctBy(w => w.Person).Count() != Waiting.Length
            || Scim.Users.DistinctBy(u => u.Person).Count() != Scim.Users.Length)
        {
            return "a person is listed twice";
        }

        if (Scim.Users.Any(u => !u.Person.IsValid || u.Data.ValueKind != System.Text.Json.JsonValueKind.Object) || Scim.Groups.DistinctBy(g => g.Id).Count() != Scim.Groups.Length)
        {
            return "the SCIM data is inconsistent";
        }

        if (Passwords.Refused.DistinctBy(r => r.UserId).Count() != Passwords.Refused.Length)
        {
            return "an account's password is refused twice";
        }

        if (Ending.Distinct().Count() != Ending.Length)
        {
            return "an account is signed out twice";
        }

        if (Pictures.DistinctBy(p => p.UserId).Count() != Pictures.Length)
        {
            return "an account has two pictures";
        }

        if (Settings?.RecoveryAdminId is not { } recovery)
        {
            return Passwords.Mode == PasswordMode.Allow ? null : "passwords are refused without a recovery administrator";
        }

        return LinkOf(recovery) is not null ? "the recovery administrator is linked"
            : Passwords.RecordOf(recovery) is not null ? "the recovery administrator's password is refused"
            : null;
    }
}

/// <summary>Who someone is. Never a username or an email address, because those can change hands.</summary>
/// <param name="Issuer">Pocket ID's address.</param>
/// <param name="Subject">The Pocket ID user ID: <c>sub</c> in tokens and <c>externalId</c> in SCIM.</param>
public sealed record PersonKey(string Issuer, string Subject)
{
    /// <summary>Gets a value indicating whether both parts are usable.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => !string.IsNullOrWhiteSpace(Issuer) && IsValidSubject(Subject);

    /// <summary>Checks a Pocket ID user ID.</summary>
    /// <param name="subject">The ID.</param>
    /// <returns>Whether it can be stored.</returns>
    public static bool IsValidSubject(string? subject) =>
        !string.IsNullOrWhiteSpace(subject) && subject.Length <= 255 && !subject.Any(char.IsControl);
}

/// <summary>Whether Pocket ID lets the person use Jellyfin, as far as the plugin has been told.</summary>
public enum AccessState
{
    /// <summary>Not known yet: linked by an administrator, and not seen since.</summary>
    Unknown,

    /// <summary>The person is in the group.</summary>
    Granted,

    /// <summary>The person was removed from the group or deleted.</summary>
    Removed,

    /// <summary>The person is disabled in Pocket ID.</summary>
    Disabled,
}

/// <summary>One person's Jellyfin account.</summary>
public sealed record AccountLink
{
    /// <summary>Gets the person.</summary>
    public required PersonKey Person { get; init; }

    /// <summary>Gets the Jellyfin user ID.</summary>
    public required Guid UserId { get; init; }

    /// <summary>Gets the last known Pocket ID username. For display only.</summary>
    public string? Username { get; init; }

    /// <summary>Gets when the link was made.</summary>
    public required DateTimeOffset LinkedAt { get; init; }

    /// <summary>Gets a value indicating whether the plugin created the Jellyfin account.</summary>
    public bool CreatedByPlugin { get; init; }

    /// <summary>Gets the person's access in Pocket ID.</summary>
    public AccessState Access { get; init; }

    /// <summary>Gets a value indicating whether the plugin, and not a person, disabled the account.</summary>
    public bool DisabledByPlugin { get; init; }

    /// <summary>Gets when <see cref="Access"/> last changed, by this server's clock.</summary>
    public DateTimeOffset? AccessChangedAt { get; init; }

    /// <summary>Gets a value indicating whether access is gone and the sessions or the account may still be open.</summary>
    public bool Closing { get; init; }

    /// <summary>
    /// Gets Jellyfin's version number of the "disabled" setting after the plugin set it. Jellyfin counts it up on
    /// every change, so it shows whether somebody else may have changed the setting unseen.
    /// </summary>
    public uint? DisabledVersion { get; init; }

    /// <summary>Gets since when a Jellyfin administrator without access has kept an enabled account. A warning.</summary>
    public DateTimeOffset? AdminKeptSince { get; init; }
}

/// <summary>An account whose creation has begun. Written before Jellyfin is asked, so that a crash leaves a trace.</summary>
public sealed record AccountSetup
{
    /// <summary>Gets the person.</summary>
    public required PersonKey Person { get; init; }

    /// <summary>Gets the random name the account has until it is ready.</summary>
    public required string SetupName { get; init; }

    /// <summary>Gets the Jellyfin user ID, once it is known.</summary>
    public Guid? UserId { get; init; }
}

/// <summary>Why a person has to wait for an administrator.</summary>
public enum WaitingReason
{
    /// <summary>A Jellyfin account that is not linked to them has the same name.</summary>
    UsernameTaken,

    /// <summary>Pocket ID sent no username, or one that Jellyfin does not allow.</summary>
    UsernameNotAllowed,
}

/// <summary>A person with access who has no account, because only an administrator can decide what to do.</summary>
public sealed record WaitingAccount
{
    /// <summary>Gets the person.</summary>
    public required PersonKey Person { get; init; }

    /// <summary>Gets the Pocket ID username.</summary>
    public required string? Username { get; init; }

    /// <summary>Gets why the person waits.</summary>
    public required WaitingReason Reason { get; init; }

    /// <summary>Gets when the person first had to wait.</summary>
    public required DateTimeOffset Since { get; init; }
}

/// <summary>A Jellyfin session that was started from Pocket ID.</summary>
public sealed record LinkedSession
{
    /// <summary>Gets the person.</summary>
    public required PersonKey Person { get; init; }

    /// <summary>Gets the Pocket ID session (<c>sid</c>), or null if the ID token had none.</summary>
    public required string? PocketIdSessionId { get; init; }

    /// <summary>Gets the Jellyfin user ID.</summary>
    public required Guid UserId { get; init; }

    /// <summary>Gets the Jellyfin device ID. The same browser keeps it for later sessions, so it is not enough alone.</summary>
    public required string DeviceId { get; init; }

    /// <summary>Gets the SHA-256 hash of the session's access token, which identifies the session.</summary>
    public required string TokenHash { get; init; }

    /// <summary>Gets when the session began.</summary>
    public required DateTimeOffset StartedAt { get; init; }
}
