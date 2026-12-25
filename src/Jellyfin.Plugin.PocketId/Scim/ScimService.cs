using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Scim;

/// <summary>A page of resources.</summary>
/// <param name="Resources">The resources.</param>
/// <param name="Total">How many there are altogether.</param>
/// <param name="StartIndex">The number of the first one, from 1.</param>
public sealed record ScimPage(IReadOnlyList<JsonObject> Resources, int Total, int StartIndex);

/// <summary>
/// Answers Pocket ID. In every sync it asks for the lists, compares them with its own data, and sends
/// what is different: first the users, then the groups. So the lists say what the plugin has really done, and
/// anything that failed or was cut off comes again.
/// </summary>
/// <param name="store">The stored state.</param>
/// <param name="accounts">The accounts.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
public sealed class ScimService(
    StateStore store, AccountService accounts, TimeProvider time, ILogger<ScimService> logger) : IDisposable
{
    private const string UserSchema = "urn:ietf:params:scim:schemas:core:2.0:User";
    private const string GroupSchema = "urn:ietf:params:scim:schemas:core:2.0:Group";
    private const int MaxPageSize = 1000;

    /// <summary>The most people, in the group or not. Far more than a home or a club has.</summary>
    internal const int MaxUsers = 10_000;

    /// <summary>The most groups.</summary>
    internal const int MaxGroups = 1_000;

    /// <summary>The largest file with the plugin's data. Every change writes it, and 10,000 usual people need about 8 MB.</summary>
    internal const int MaxSize = 32 * 1024 * 1024;

    private static readonly TimeSpan ContactPrecision = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SeenPrecision = TimeSpan.FromDays(1);
    private static readonly TimeSpan UnlinkedLifetime = TimeSpan.FromDays(30);

    // One change at a time. Pocket ID gives up on a request after 30 seconds, and a large group can take longer.
    // The request then goes on here, and the next sync's changes wait for it.
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly Lock _lock = new();
    private bool _syncBegan;
    private bool _groupsAsked;
    private string? _groupAsked;

    private PocketIdSettings Settings =>
        store.Current.Settings ?? throw new ScimException(503, null, "The service is not available.", ScimProblem.Failed);

    /// <inheritdoc />
    public void Dispose() => _writes.Dispose();

    /// <summary>Lists the people whose linked account has access, or who are disabled in Pocket ID.</summary>
    /// <param name="startIndex">The number of the first one to return, from 1.</param>
    /// <param name="count">How many to return at most.</param>
    /// <returns>The page.</returns>
    public async Task<ScimPage> ListUsersAsync(int? startIndex, int? count)
    {
        if (startIndex is null or <= 1)
        {
            await BeginSyncAsync().ConfigureAwait(false);
        }

        return Page(accounts.FindListed(), Describe, startIndex, count);
    }

    /// <summary>Gets one person.</summary>
    /// <param name="id">The Pocket ID user ID.</param>
    /// <returns>The resource.</returns>
    /// <exception cref="ScimException">There is no such person.</exception>
    public JsonObject GetUser(string id)
    {
        var person = RequireUser(id);
        return Describe(accounts.FindListed(person) ?? new ListedPerson(person, store.Current.ScimUserOf(person)));
    }

    /// <summary>Takes in a person. Sending someone again is not an error, because an answer can get lost.</summary>
    /// <param name="received">The person.</param>
    /// <returns>The resource, and whether it is new.</returns>
    public Task<(JsonObject Resource, bool IsNew)> CreateUserAsync(ReceivedUser received) =>
        WriteAsync(() => StoreUserAsync(received));

    /// <summary>Replaces a person's data.</summary>
    /// <param name="id">The Pocket ID user ID.</param>
    /// <param name="received">The person.</param>
    /// <returns>The resource.</returns>
    /// <exception cref="ScimException">There is no such person, or the body is about someone else.</exception>
    public Task<JsonObject> ReplaceUserAsync(string id, ReceivedUser received) => WriteAsync(async () =>
    {
        RequireUser(id);
        RequireSame(id, received.ExternalId);
        return (await StoreUserAsync(received).ConfigureAwait(false)).Resource;
    });

    /// <summary>Takes in that a person was removed.</summary>
    /// <param name="id">The Pocket ID user ID.</param>
    /// <returns>A task.</returns>
    /// <exception cref="ScimException">There is no such person.</exception>
    public Task DeleteUserAsync(string id) => WriteAsync(async () =>
    {
        await accounts.ReceiveDeletionAsync(RequireUser(id)).ConfigureAwait(false);
        return true;
    });

    /// <summary>Lists the groups.</summary>
    /// <param name="startIndex">The number of the first one to return, from 1.</param>
    /// <param name="count">How many to return at most.</param>
    /// <returns>The page.</returns>
    public ScimPage ListGroups(int? startIndex, int? count)
    {
        lock (_lock)
        {
            (_groupsAsked, _groupAsked) = (true, Settings.ScimGroupId);
        }

        return Page([.. store.Current.Scim.Groups.OrderBy(g => g.Id, StringComparer.Ordinal)], Describe, startIndex, count);
    }

    /// <summary>Gets one group.</summary>
    /// <param name="id">The Pocket ID group ID.</param>
    /// <returns>The resource.</returns>
    /// <exception cref="ScimException">There is no such group.</exception>
    public JsonObject GetGroup(string id) => Describe(RequireGroup(id));

    /// <summary>Takes in a group and its members.</summary>
    /// <param name="received">The group.</param>
    /// <returns>The resource, and whether it is new.</returns>
    /// <exception cref="ScimException">Something could not be done for a member. The rest was done.</exception>
    public Task<(JsonObject Resource, bool IsNew)> CreateGroupAsync(ReceivedGroup received) => WriteAsync(async () =>
    {
        var isNew = store.Current.Scim.Groups.All(g => g.Id != received.ExternalId);
        return (await StoreGroupAsync(received).ConfigureAwait(false), isNew);
    });

    /// <summary>Replaces a group and its members.</summary>
    /// <param name="id">The Pocket ID group ID.</param>
    /// <param name="received">The group.</param>
    /// <returns>The resource.</returns>
    /// <exception cref="ScimException">There is no such group, or something could not be done for a member.</exception>
    public Task<JsonObject> ReplaceGroupAsync(string id, ReceivedGroup received) => WriteAsync(async () =>
    {
        RequireGroup(id);
        RequireSame(id, received.ExternalId);
        return await StoreGroupAsync(received).ConfigureAwait(false);
    });

    /// <summary>Takes in that a group was removed. Without the configured group nobody has access.</summary>
    /// <param name="id">The Pocket ID group ID.</param>
    /// <returns>A task.</returns>
    /// <exception cref="ScimException">There is no such group, or it could not be done for a member.</exception>
    public Task DeleteGroupAsync(string id) => WriteAsync(async () =>
    {
        RequireGroup(id);
        if (id == Settings.ScimGroupId)
        {
            RecordFailure(ScimProblem.GroupRemoved);
            await RemoveLeaversAsync([]).ConfigureAwait(false);
        }

        store.Update(s => s with { Scim = s.Scim with { Groups = s.Scim.Groups.RemoveAll(g => g.Id == id) } });
        return true;
    });

    /// <summary>Notes that a request succeeded.</summary>
    public void RecordContact()
    {
        var now = time.GetUtcNow();
        if (store.Current.Scim.LastContactAt is not { } last || now - last >= ContactPrecision)
        {
            store.Update(s => s with { Scim = s.Scim with { LastContactAt = now } });
        }
    }

    /// <summary>Notes what went wrong, for the administrator.</summary>
    /// <param name="problem">What.</param>
    public void RecordFailure(ScimProblem problem)
    {
        var now = time.GetUtcNow();
        if (store.Current.Scim.LastFailure is not { } last || last.Problem != problem || now - last.At >= ContactPrecision)
        {
            store.Update(s => s with { Scim = s.Scim with { LastFailure = new ScimFailure(problem, now) } });
        }
    }

    private static ScimPage Page<T>(IReadOnlyList<T> all, Func<T, JsonObject> describe, int? startIndex, int? count)
    {
        // Both limits are SCIM's: anything below 1 means 1, and a negative count means none.
        var start = Math.Max(startIndex ?? 1, 1);
        var size = Math.Clamp(count ?? MaxPageSize, 0, MaxPageSize);
        return new ScimPage([.. all.Skip(start - 1).Take(size).Select(describe)], all.Count, start);
    }

    private static void RequireSame(string id, string externalId)
    {
        if (id != externalId)
        {
            throw new ScimException(400, "mutability", "externalId cannot change.");
        }
    }

    /// <summary>The first request of every sync.</summary>
    private async Task BeginSyncAsync()
    {
        var group = Settings.ScimGroupId;
        ScimProblem? problem;
        lock (_lock)
        {
            // What the sync before this one did.
            problem = _syncBegan && !_groupsAsked ? ScimProblem.GroupsNotSent
                : _groupsAsked && group is not null && group == _groupAsked
                    && store.Current.Scim.Groups.All(g => g.Id != group) ? ScimProblem.GroupRemoved
                : null;
            (_syncBegan, _groupsAsked) = (true, false);
        }

        if (problem is { } found)
        {
            RecordFailure(found);
        }

        // Not a matter of SCIM: this is only a good moment to try again what failed.
        await accounts.ApplyPasswordsAsync().ConfigureAwait(false);
        if (!await accounts.EnforceAsync().ConfigureAwait(false))
        {
            RecordFailure(ScimProblem.Failed);
        }

        // Someone who was never in the group is not in the list, so Pocket ID never says that they are gone.
        var old = time.GetUtcNow() - UnlinkedLifetime;
        if (store.Current.Scim.Users.Any(u => IsForgotten(store.Current, u)))
        {
            store.Update(s => s with { Scim = s.Scim with { Users = s.Scim.Users.RemoveAll(u => IsForgotten(s, u)) } });
        }

        bool IsForgotten(PocketIdState state, ScimUser user) => user.SeenAt < old && state.LinkOf(user.Person) is null;
    }

    private async Task<(JsonObject Resource, bool IsNew)> StoreUserAsync(ReceivedUser received)
    {
        var person = new PersonKey(Settings.IssuerUrl, received.ExternalId);
        var now = time.GetUtcNow();
        var known = store.Current.ScimUserOf(person);
        // The same object, so that nothing is saved when nothing is new.
        var user = known is not null && known.Active == received.Active && now - known.SeenAt < SeenPrecision
            && JsonElement.DeepEquals(known.Data, received.Data)
            ? known
            : new ScimUser { Person = person, Active = received.Active, Data = received.Data, SeenAt = now };

        // Pocket ID goes on with the others, so nobody who is there already is left out: they can still be changed and removed.
        if (known is null && store.Current.LinkOf(person) is null && (store.Current.Scim.Users.Length >= MaxUsers || store.Size >= MaxSize))
        {
            throw TooMany();
        }

        var wasKnown = await accounts.ReceiveUserAsync(user).ConfigureAwait(false);
        return (GetUser(received.ExternalId), !wasKnown);
    }

    private async Task<JsonObject> StoreGroupAsync(ReceivedGroup received)
    {
        var isConfigured = received.ExternalId == Settings.ScimGroupId;
        var group = new ScimGroup
        {
            Id = received.ExternalId,
            DisplayName = received.DisplayName,
            Members = isConfigured ? [] : received.Members,
        };

        // Never the configured one: it takes access away.
        var groups = store.Current.Scim.Groups;
        var known = groups.FirstOrDefault(g => g.Id == group.Id);
        if (!isConfigured && ((known is null && groups.Length >= MaxGroups)
            || (store.Size >= MaxSize && (known is null || group.Members.Length > known.Members.Length))))
        {
            throw TooMany();
        }

        store.Update(s => s with
        {
            // In its old place, so that nothing is written if it is the same.
            Scim = s.Scim with { Groups = known is null ? s.Scim.Groups.Add(group) : s.Scim.Groups.Replace(known, group) },
        });
        if (isConfigured)
        {
            await StoreMembersAsync(received.Members).ConfigureAwait(false);
        }

        return Describe(group);
    }

    /// <summary>
    /// Goes on after a problem with one person, so that it holds nobody else back. Each person is saved on
    /// their own, and only those who are done are shown as members, so Pocket ID sends the others again.
    /// </summary>
    private async Task StoreMembersAsync(ImmutableArray<string> members)
    {
        await RemoveLeaversAsync(members).ConfigureAwait(false);
        var (waiting, unknown, failed) = (0, 0, 0);
        foreach (var member in members)
        {
            try
            {
                if (!await accounts.ReceiveMemberAsync(new PersonKey(Settings.IssuerUrl, member)).ConfigureAwait(false))
                {
                    unknown++;
                }
            }
            catch (AccountProblemException exception) when (exception.Problem == AccountProblem.Waiting)
            {
                waiting++;
            }
            catch (Exception exception) when (exception is not (StoreUnavailableException or ScimException))
            {
                Log.ScimFailed(logger, exception);
                failed++;
            }
        }

        if (failed > 0)
        {
            throw NotAll();
        }

        if (waiting > 0)
        {
            throw new ScimException(
                409, "uniqueness", "Someone's username is taken or not allowed. An administrator has to decide in Jellyfin.", ScimProblem.SomeoneWaits);
        }

        if (unknown > 0)
        {
            throw ScimException.Invalid("A member is not known. Send the user first.");
        }
    }

    private async Task RemoveLeaversAsync(ImmutableArray<string> members)
    {
        var failed = false;
        var stay = members.ToHashSet(StringComparer.Ordinal);
        var state = store.Current;
        foreach (var user in state.Scim.Users.Where(u =>
            !stay.Contains(u.Person.Subject) && (u.InGroup || state.Waiting.Any(w => w.Person == u.Person))))
        {
            try
            {
                await accounts.ReceiveLeaverAsync(user.Person).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not StoreUnavailableException)
            {
                Log.ScimFailed(logger, exception);
                failed = true;
            }
        }

        if (failed)
        {
            throw NotAll();
        }
    }

    private static ScimException TooMany() =>
        new(507, null, "There are too many people, groups or members. Allow the client only the group for Jellyfin.", ScimProblem.TooMany);

    private static ScimException NotAll() => new(500, null, "Not everything could be done.", ScimProblem.Failed);

    private async Task<T> WriteAsync<T>(Func<Task<T>> action)
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _writes.Release();
        }
    }

    private PersonKey RequireUser(string id)
    {
        var person = new PersonKey(Settings.IssuerUrl, id);
        return store.Current.ScimUserOf(person) is not null || accounts.FindListed(person) is not null
            ? person
            : throw ScimException.NotFound();
    }

    private ScimGroup RequireGroup(string id) =>
        store.Current.Scim.Groups.FirstOrDefault(g => g.Id == id) ?? throw ScimException.NotFound();

    private JsonObject Describe(ListedPerson listed)
    {
        var (person, user) = listed;
        JsonObject resource;
        if (user is not null)
        {
            resource = JsonObject.Create(user.Data)!;
            resource["active"] = user.Active;
        }
        else
        {
            // Nothing was sent yet. No username is the same as this one, so Pocket ID sends the real data.
            resource = new JsonObject
            {
                ["schemas"] = new JsonArray(UserSchema),
                ["externalId"] = person.Subject,
                ["userName"] = person.Subject,
                ["active"] = true,
            };
        }

        return Identify(resource, "User", person.Subject);
    }

    private JsonObject Describe(ScimGroup group)
    {
        IEnumerable<string> members = group.Id == Settings.ScimGroupId
            ? accounts.FindListed().Where(x => x.User is not { InGroup: false }).Select(x => x.Person.Subject)
            : group.Members;
        return Identify(
            new JsonObject
            {
                ["schemas"] = new JsonArray(GroupSchema),
                ["externalId"] = group.Id,
                ["displayName"] = group.DisplayName,
                ["members"] = new JsonArray([.. members.Select(m => new JsonObject { ["value"] = m })]),
            },
            "Group",
            group.Id);
    }

    /// <summary>
    /// The ID is Pocket ID's own. It never changes and is never used for someone else, also when a person is removed and
    /// added again or gets another account.
    /// </summary>
    private JsonObject Identify(JsonObject resource, string type, string id)
    {
        resource["id"] = id;
        resource["meta"] = new JsonObject
        {
            ["resourceType"] = type,
            ["location"] = $"{Settings.PublicUrl}/PocketId/scim/v2/{type}s/{id}",
        };
        return resource;
    }
}
