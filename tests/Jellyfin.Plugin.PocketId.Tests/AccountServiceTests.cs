using System.Net;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.PocketId.Tests;

public sealed class AccountServiceTests : IDisposable
{
    private static readonly ClientDevice Browser = new("device", "Firefox", IPAddress.Loopback);

    private readonly TestFolder _folder = new();
    private readonly FakeJellyfin _jellyfin = new();
    private readonly TestClock _clock = new();
    private StateStore _store;
    private AccountService _accounts;

    public AccountServiceTests()
    {
        _store = _folder.OpenStore();
        _accounts = NewService();
    }

    public void Dispose()
    {
        _accounts.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public async Task A_new_person_gets_an_ordinary_account_with_a_password()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        var user = Assert.Single(_jellyfin.Users);
        Assert.Equal(new JellyfinUser(id, "alice", false, false, true, RefusingAuthenticationProvider.JellyfinId), user);
        var link = Assert.Single(_store.Current.Links);
        Assert.Equal((id, true, AccessState.Granted, false), (link.UserId, link.CreatedByPlugin, link.Access, link.DisabledByPlugin));
        Assert.Empty(_store.Current.Setups);
        Assert.Equal(id, await _accounts.PrepareSignInAsync(Person("alice")));
        Assert.Single(_jellyfin.Users);
    }

    [Fact]
    public async Task An_account_is_locked_under_a_random_name_until_its_link_is_saved()
    {
        var steps = new List<string>();
        _jellyfin.Before = step =>
        {
            steps.Add(step);
            if (step is "RenameAsync" or "SetDisabledAsync")
            {
                var user = Assert.Single(_jellyfin.Users);
                Assert.True(user is { IsDisabled: true, HasPassword: true });
                Assert.Equal(user.Id, Assert.Single(_folder.OpenStore().Current.Links).UserId);
            }
        };
        _jellyfin.After = step =>
        {
            if (step == "CreateAsync")
            {
                var user = Assert.Single(_jellyfin.Users);
                Assert.True(user is { IsDisabled: true, HasPassword: true });
                Assert.Matches("^pocketid-setup-[0-9a-f]{64}$", user.Name);
            }
        };
        await _accounts.PrepareSignInAsync(Person("alice"));
        Assert.Equal(
            ["CreateAsync", "SecureNewAccountAsync", "EndAllSessionsAsync", "RenameAsync", "EndAllSessionsAsync", "SetDisabledAsync"], steps);
    }

    public static TheoryData<string, string> CrashPoints()
    {
        var points = new TheoryData<string, string>();
        foreach (var step in new[] { "CreateAsync", "SecureNewAccountAsync", "EndAllSessionsAsync", "RenameAsync", "SetDisabledAsync" })
        {
            foreach (var moment in new[] { "before", "after", "write after" })
            {
                points.Add(step, moment);
            }
        }

        return points;
    }

    [Theory]
    [MemberData(nameof(CrashPoints))]
    public async Task A_crash_at_any_step_leaves_nothing_open_and_can_be_finished(string step, string moment)
    {
        void Crash(string at)
        {
            if (at == step)
            {
                _jellyfin.Before = _jellyfin.After = null;
                throw new IOException("crash");
            }
        }

        _jellyfin.Before = moment == "before" ? Crash : null;
        _jellyfin.After = moment switch
        {
            "after" => Crash,
            "write after" => at =>
            {
                if (at == step)
                {
                    _jellyfin.After = null;
                    _folder.FailWrites();
                }
            },
            _ => null,
        };
        await Assert.ThrowsAnyAsync<Exception>(() => _accounts.PrepareSignInAsync(Person("alice")));
        if (Directory.Exists(_folder.StateFile + ".tmp"))
        {
            _folder.AllowWrites();
        }

        // Before any repair: whoever has a name that others can know is locked, or complete.
        Assert.All(_jellyfin.Users.Where(u => u.Name == "alice"), u => Assert.True(
            u.HasPassword && _folder.OpenStore().Current.LinkOf(u.Id) is not null));

        Restart();
        await _accounts.RecoverAsync();
        Assert.All(_jellyfin.Users, u => Assert.True(u.HasPassword));
        Assert.All(_jellyfin.Users.Where(u => u.Name != "alice"), u => Assert.True(u.IsDisabled));

        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        Assert.Equal(new JellyfinUser(id, "alice", false, false, true, RefusingAuthenticationProvider.JellyfinId), Assert.Single(_jellyfin.Users));
        Assert.Equal(id, Assert.Single(_store.Current.Links).UserId);
        Assert.Empty(_store.Current.Setups);
    }

    [Theory]
    [MemberData(nameof(CrashPoints))]
    public async Task A_sign_in_right_after_a_failure_finishes_the_same_account(string step, string moment)
    {
        if (moment == "write after")
        {
            _jellyfin.After = at =>
            {
                if (at == step)
                {
                    _jellyfin.After = null;
                    _folder.FailWrites();
                }
            };
        }
        else
        {
            void Fail(string at)
            {
                if (at == step)
                {
                    _jellyfin.Before = _jellyfin.After = null;
                    throw new IOException("failure");
                }
            }

            _jellyfin.Before = moment == "before" ? Fail : null;
            _jellyfin.After = moment == "after" ? Fail : null;
        }

        await Assert.ThrowsAnyAsync<Exception>(() => _accounts.PrepareSignInAsync(Person("alice")));
        if (Directory.Exists(_folder.StateFile + ".tmp"))
        {
            _folder.AllowWrites();
        }

        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        Assert.Equal(new JellyfinUser(id, "alice", false, false, true, RefusingAuthenticationProvider.JellyfinId), Assert.Single(_jellyfin.Users));
    }

    [Fact]
    public async Task Simultaneous_first_sign_ins_make_one_account()
    {
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => _accounts.PrepareSignInAsync(Person("alice")))));
        Assert.Equal(Assert.Single(_jellyfin.Users).Id, Assert.Single(ids.Distinct()));
    }

    [Theory]
    [InlineData("alice")]
    [InlineData("ALICE")]
    public async Task A_username_clash_takes_nothing_over(string existing)
    {
        var other = _jellyfin.Add(existing, admin: true);
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("alice")));
        Assert.Equal(other, Assert.Single(_jellyfin.Users));
        Assert.Empty(_store.Current.Links);
        var waiting = Assert.Single(_store.Current.Waiting);
        Assert.Equal(("alice", WaitingReason.UsernameTaken), (waiting.Username, waiting.Reason));

        // Asking again adds nothing and keeps the date.
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("alice")));
        Assert.Equal(waiting, Assert.Single(_store.Current.Waiting));
    }

    [Fact]
    public async Task A_name_taken_in_the_last_moment_is_a_clash_too()
    {
        JellyfinUser? other = null;
        _jellyfin.Before = step => other ??= step == "RenameAsync" ? _jellyfin.Add("alice") : null;
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("alice")));
        Assert.Equal(other, _jellyfin.FindByName("alice"));
        Assert.True(_jellyfin.Users.Single(u => u != other) is { IsDisabled: true, HasPassword: true });
        Assert.Empty(_store.Current.Links);
        Assert.Empty(_store.Current.Ending);

        // When the name is free again the unfinished account is used.
        _jellyfin.Delete(other!.Id);
        await _accounts.PrepareSignInAsync(Person("alice"));
        Assert.Equal("alice", Assert.Single(_jellyfin.Users).Name);
        Assert.Empty(_store.Current.Waiting);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\nb")]
    [InlineData("name\n")]
    [InlineData(" name")]
    [InlineData("<b>")]
    [InlineData("PocketID-setup-me")]
    public async Task A_name_that_Jellyfin_refuses_waits_and_is_not_changed_into_another(string? name)
    {
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("person", name)));
        Assert.Empty(_jellyfin.Users);
        Assert.Equal(WaitingReason.UsernameNotAllowed, Assert.Single(_store.Current.Waiting).Reason);
    }

    [Theory]
    [InlineData("Zoë O'Neil-1_x@example.com+tag")]
    [InlineData("名前")]
    public async Task Every_name_that_Jellyfin_allows_is_used(string name)
    {
        await _accounts.PrepareSignInAsync(Person("person", name));
        Assert.Equal(name, Assert.Single(_jellyfin.Users).Name);
    }

    [Fact]
    public async Task An_administrator_can_give_a_waiting_person_another_name()
    {
        _jellyfin.Add("alice");
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("alice")));
        await AssertProblemAsync(AccountProblem.UsernameNotUsable, () => _accounts.CreateForWaitingAsync(Person("alice").Person, "Alice"));
        Assert.Equal("alice", Assert.Single(_store.Current.Waiting).Username);

        var id = await _accounts.CreateForWaitingAsync(Person("alice").Person, "alice2");
        Assert.Empty(_store.Current.Waiting);
        Assert.Equal(id, await _accounts.PrepareSignInAsync(Person("alice")));
        await AssertProblemAsync(AccountProblem.NotFound, () => _accounts.CreateForWaitingAsync(Person("alice").Person, "alice3"));
    }

    [Fact]
    public async Task An_administrator_can_give_a_waiting_person_the_existing_account_or_forget_them()
    {
        var existing = _jellyfin.Add("alice");
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("alice")));
        await _accounts.DismissWaitingAsync(Person("alice").Person);
        Assert.Empty(_store.Current.Waiting);
        await AssertProblemAsync(AccountProblem.NotFound, () => _accounts.DismissWaitingAsync(Person("alice").Person));

        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(Person("alice")));
        await _accounts.LinkAsync(Person("alice").Person, existing.Id);
        Assert.Empty(_store.Current.Waiting);
        Assert.Equal("alice", Assert.Single(_store.Current.Links).Username);
        Assert.Equal(existing.Id, await _accounts.PrepareSignInAsync(Person("alice")));
        Assert.Equal(existing, Assert.Single(_jellyfin.Users));
    }

    [Fact]
    public async Task An_account_a_person_disabled_stays_disabled()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        _jellyfin.Change(id, u => u with { IsDisabled = true });
        await AssertProblemAsync(AccountProblem.AccountDisabled, () => _accounts.PrepareSignInAsync(Person("alice")));
        Assert.True(_jellyfin.Find(id)!.IsDisabled);
    }

    [Fact]
    public async Task An_account_the_plugin_disabled_is_enabled_when_access_is_back()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        _jellyfin.Change(id, u => u with { IsDisabled = true });
        _store.Update(s => s.WithLink(s.LinkOf(id)! with { DisabledByPlugin = true, Access = AccessState.Removed }));

        Assert.Equal(id, await _accounts.PrepareSignInAsync(Person("alice")));
        Assert.False(Assert.Single(_jellyfin.Users).IsDisabled);
        Assert.True(_store.Current.LinkOf(id) is { DisabledByPlugin: false, Access: AccessState.Granted });

        // A person disables it now, so the plugin must not enable it again.
        _jellyfin.Change(id, u => u with { IsDisabled = true });
        await AssertProblemAsync(AccountProblem.AccountDisabled, () => _accounts.PrepareSignInAsync(Person("alice")));
    }

    [Fact]
    public async Task A_new_Pocket_ID_username_changes_nothing_in_Jellyfin()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        Assert.Equal(id, await _accounts.PrepareSignInAsync(Person("alice", "alice-new")));
        Assert.Equal("alice", Assert.Single(_jellyfin.Users).Name);
        Assert.Equal("alice-new", _store.Current.LinkOf(id)!.Username);
    }

    [Fact]
    public async Task The_same_name_or_ID_at_another_issuer_is_another_person()
    {
        await _accounts.PrepareSignInAsync(Person("alice"));
        var other = Person("alice") with { Person = new PersonKey("https://id.example.org", "alice") };
        await AssertProblemAsync(AccountProblem.Waiting, () => _accounts.PrepareSignInAsync(other));
        Assert.Single(_store.Current.Links);
    }

    [Fact]
    public async Task A_deleted_account_is_made_again()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        _jellyfin.Delete(id);
        var next = await _accounts.PrepareSignInAsync(Person("alice"));
        Assert.NotEqual(id, next);
        Assert.Equal(next, Assert.Single(_store.Current.Links).UserId);
    }

    [Fact]
    public async Task A_session_is_recorded_and_the_record_survives_a_restart()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        var session = await _accounts.StartSessionAsync(Person("alice"), id, Browser);
        Restart();
        await _accounts.RecoverAsync();
        var record = Assert.Single(_store.Current.Sessions);
        Assert.Equal(("sid-alice", id, "device"), (record.PocketIdSessionId, record.UserId, record.DeviceId));
        Assert.Equal(Secrets.Hash(session.AccessToken), record.TokenHash);
        Assert.DoesNotContain(session.AccessToken, await File.ReadAllTextAsync(_folder.StateFile), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Records_of_ended_sessions_are_removed()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        var first = await _accounts.StartSessionAsync(Person("alice"), id, Browser);
        await _jellyfin.EndSessionAsync(id, Secrets.Hash(first.AccessToken));
        var second = await _accounts.StartSessionAsync(Person("alice"), id, Browser);
        Assert.Equal(Secrets.Hash(second.AccessToken), Assert.Single(_store.Current.Sessions).TokenHash);
        await _jellyfin.EndSessionAsync(id, Secrets.Hash(second.AccessToken));
        await _accounts.RecoverAsync();
        Assert.Empty(_store.Current.Sessions);
    }

    [Fact]
    public async Task A_session_that_cannot_be_recorded_is_ended()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        _jellyfin.After = _ => _folder.FailWrites();
        await Assert.ThrowsAnyAsync<Exception>(() => _accounts.StartSessionAsync(Person("alice"), id, Browser));
        Assert.Single(_jellyfin.Devices);
        Assert.Equal(0, _jellyfin.TokenCount);
        _folder.AllowWrites();
    }

    [Theory]
    [InlineData(SignInRefusal.RemoteAccess)]
    [InlineData(SignInRefusal.Schedule)]
    public async Task Jellyfins_own_rules_stop_a_session(SignInRefusal refusal)
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        _jellyfin.Refusal = refusal;
        var refused = await Assert.ThrowsAsync<SignInRefusedException>(() => _accounts.StartSessionAsync(Person("alice"), id, Browser));
        Assert.Equal(refusal, refused.Refusal);
        Assert.Empty(_jellyfin.Devices);
    }

    [Fact]
    public async Task No_session_starts_after_access_or_link_changed()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        _store.Update(s => s.WithLink(s.LinkOf(id)! with { Access = AccessState.Removed }));
        await AssertProblemAsync(AccountProblem.AccessChanged, () => _accounts.StartSessionAsync(Person("alice"), id, Browser));

        await _accounts.PrepareSignInAsync(Person("alice"));
        await _accounts.UnlinkAsync(id);
        await AssertProblemAsync(AccountProblem.AccessChanged, () => _accounts.StartSessionAsync(Person("alice"), id, Browser));
        Assert.Empty(_jellyfin.Devices);
    }

    [Fact]
    public async Task Unlinking_ends_every_session_and_keeps_the_account()
    {
        var id = await _accounts.PrepareSignInAsync(Person("alice"));
        await _accounts.StartSessionAsync(Person("alice"), id, Browser);
        _jellyfin.NewToken(id);
        var other = _jellyfin.NewToken(_jellyfin.Add("other").Id);
        var before = _jellyfin.Find(id);
        Assert.True(await _accounts.UnlinkAsync(id));
        Assert.Equal(1, _jellyfin.TokenCount);
        Assert.NotNull(_jellyfin.UserOfToken(other));
        Assert.Equal(before, _jellyfin.Find(id));
        Assert.False(before!.IsDisabled);
        Assert.Empty(_store.Current.Ending);
        Assert.Empty(_store.Current.Links);
        Assert.Empty(_store.Current.Sessions);
        await AssertProblemAsync(AccountProblem.NotFound, () => _accounts.UnlinkAsync(id));
    }

    [Fact]
    public async Task One_person_and_one_user_have_at_most_one_link()
    {
        var (one, two) = (_jellyfin.Add("one"), _jellyfin.Add("two"));
        await _accounts.LinkAsync(Person("alice").Person, one.Id);
        await AssertProblemAsync(AccountProblem.UserAlreadyLinked, () => _accounts.LinkAsync(Person("bob").Person, one.Id));
        await AssertProblemAsync(AccountProblem.PersonAlreadyLinked, () => _accounts.LinkAsync(Person("alice").Person, two.Id));
        await AssertProblemAsync(AccountProblem.UserNotFound, () => _accounts.LinkAsync(Person("bob").Person, Guid.NewGuid()));
    }

    [Fact]
    public async Task Self_linking_needs_the_session_it_began_with()
    {
        var user = _jellyfin.Add("alice");
        var proof = Secrets.Hash(_jellyfin.NewToken(user.Id));
        await _jellyfin.EndSessionAsync(user.Id, proof);
        await AssertProblemAsync(AccountProblem.AccessChanged, () => LinkOwnAsync(Person("alice") with { Username = null }, proof));

        proof = Secrets.Hash(_jellyfin.NewToken(user.Id));
        await LinkOwnAsync(Person("alice"), proof);
        Assert.False(_store.Current.LinkOf(user.Id)!.CreatedByPlugin);

        Task LinkOwnAsync(PocketIdIdentity identity, string session) =>
            _accounts.LinkOwnAsync(identity, user.Id, session, FakeJellyfin.PasswordOf("alice"), Browser);
    }

    [Fact]
    public async Task The_recovery_administrator_is_never_linked()
    {
        var admin = _jellyfin.Add("recovery", admin: true);
        await SaveRecoveryAsync(admin.Id);
        await AssertProblemAsync(AccountProblem.RecoveryAdmin, () => _accounts.LinkAsync(Person("alice").Person, admin.Id));

        var linked = _jellyfin.Add("linked", admin: true);
        await _accounts.LinkAsync(Person("alice").Person, linked.Id);
        var ordinary = _jellyfin.Add("ordinary");
        var disabled = _jellyfin.Add("disabled", admin: true, disabled: true);
        var open = _jellyfin.Add("open", admin: true, password: false);
        foreach (var id in new[] { linked.Id, ordinary.Id, disabled.Id, open.Id, Guid.NewGuid(), Guid.Empty })
        {
            await AssertProblemAsync(AccountProblem.NotSuitableForRecovery, () => SaveRecoveryAsync(id));
        }

        Assert.Equal(admin.Id, _store.Current.Settings!.RecoveryAdminId);
    }

    [Fact]
    public async Task An_unfinished_account_cannot_be_linked_to_someone_else()
    {
        _jellyfin.Before = step =>
        {
            if (step == "RenameAsync")
            {
                throw new IOException("crash");
            }
        };
        await Assert.ThrowsAsync<IOException>(() => _accounts.PrepareSignInAsync(Person("alice")));
        var unfinished = Assert.Single(_jellyfin.Users);
        await AssertProblemAsync(AccountProblem.UserAlreadyLinked, () => _accounts.LinkAsync(Person("bob").Person, unfinished.Id));
    }

    private static PocketIdIdentity Person(string subject) => Person(subject, subject);

    private static PocketIdIdentity Person(string subject, string? name) =>
        new(new PersonKey("https://id.example.com", subject), name, "sid-" + subject) { AskedAt = DateTimeOffset.MaxValue, StartedAt = DateTimeOffset.MaxValue };

    private static async Task AssertProblemAsync(AccountProblem expected, Func<Task> action) =>
        Assert.Equal(expected, (await Assert.ThrowsAsync<AccountProblemException>(action)).Problem);

    private Task SaveRecoveryAsync(Guid id) => _accounts.SaveSettingsAsync(_ => new PocketIdSettings
    {
        PublicUrl = "https://example.com",
        IssuerUrl = "https://id.example.com",
        ClientId = "client",
        ClientSecret = "secret",
        GroupName = "group",
        RecoveryAdminId = id,
    });

    private void Restart()
    {
        _accounts.Dispose();
        _store = _folder.OpenStore();
        _accounts = NewService();
    }

    private AccountService NewService() => new(_store, _jellyfin, _clock, NullLogger<AccountService>.Instance);
}
