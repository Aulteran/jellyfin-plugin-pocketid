using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Whole syncs: what Pocket ID would send, what happens to the accounts, and that a second sync is quiet.</summary>
public sealed class ScimTests : HostTest
{
    private static readonly SyncUser Alice = new("id-alice", "alice");
    private static readonly SyncUser Bob = new("id-bob", "bob");

    [Fact]
    public async Task Someone_who_is_added_disabled_enabled_removed_and_added_again_keeps_one_account()
    {
        using var pocketId = Host.NewSync();
        var local = Host.Jellyfin.Add("local");
        pocketId.Add(Alice);
        Assert.Equal(["POST Users 201", "POST Groups 201"], await SyncAsync(pocketId));
        var id = User("alice").Id;
        Assert.True(User("alice") is { IsDisabled: false, IsAdministrator: false, HasPassword: true });

        var token = Host.Jellyfin.NewToken(id);
        pocketId.Add(Alice with { Disabled = true });
        Assert.Equal(["PUT Users/id-alice 200"], await SyncAsync(pocketId));
        AssertClosed(id, AccessState.Disabled);
        Assert.Null(Host.Jellyfin.UserOfToken(token));

        pocketId.Add(Alice);
        Assert.Equal(["PUT Users/id-alice 200"], await SyncAsync(pocketId));
        AssertOpen(id);

        Host.Jellyfin.NewToken(id);
        pocketId.Add(Alice with { Groups = [] });
        Assert.Equal(["DELETE Users/id-alice 204", "PUT Groups/group-family 200"], await SyncAsync(pocketId), StringComparer.Ordinal);
        AssertClosed(id, AccessState.Removed);
        Assert.Equal(0, Host.Jellyfin.TokenCount);

        pocketId.Add(Alice);
        Assert.Equal(["POST Users 201", "PUT Groups/group-family 200"], await SyncAsync(pocketId));
        AssertOpen(id);
        Assert.Equal([local, User("alice")], Host.Jellyfin.Users);
    }

    [Fact]
    public async Task Someone_who_leaves_the_group_and_stays_visible_to_Pocket_ID_loses_access()
    {
        using var pocketId = Host.NewSync();
        pocketId.Groups["group-other"] = "Other";
        pocketId.Allowed = [PluginHost.GroupId, "group-other"];
        pocketId.Add(Alice with { Groups = [PluginHost.GroupId, "group-other"] });
        await pocketId.SyncAsync();
        AssertOpen(User("alice").Id);
        Assert.Empty(await pocketId.SyncAsync());

        pocketId.Add(Alice with { Groups = ["group-other"] });
        Assert.Equal(["PUT Groups/group-family 200"], await pocketId.SyncAsync());
        AssertClosed(User("alice").Id, AccessState.Removed);

        // Nobody without access is ever in the list, so Pocket ID sends them again. That must change nothing.
        Assert.Equal(["POST Users 200"], await pocketId.SyncAsync());
        AssertClosed(User("alice").Id, AccessState.Removed);
        Assert.Empty(await ListedAsync(pocketId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_members_of_the_configured_group_get_an_account(bool restricted)
    {
        using var pocketId = Host.NewSync();
        pocketId.Groups["group-other"] = "Family";
        pocketId.Allowed = restricted ? [PluginHost.GroupId, "group-other"] : null;
        pocketId.Add(Alice);
        pocketId.Add(Bob with { Groups = ["group-other"] });
        await pocketId.SyncAsync();
        Assert.Equal("alice", Assert.Single(Host.Jellyfin.Users).Name);
        Assert.Equal(["id-alice"], await ListedAsync(pocketId));
    }

    [Fact]
    public async Task Without_a_configured_group_nobody_gets_access_until_it_is_chosen()
    {
        Host.Configure(s => s with { ScimGroupId = null });
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        Assert.Empty(Host.Jellyfin.Users);

        await Host.Accounts.SaveSettingsAsync(s => s! with { ScimGroupId = PluginHost.GroupId });
        await SyncAsync(pocketId);
        AssertOpen(User("alice").Id);
    }

    [Fact]
    public async Task Another_group_means_other_people()
    {
        using var pocketId = Host.NewSync();
        pocketId.Groups["group-other"] = "Other";
        pocketId.Allowed = [PluginHost.GroupId, "group-other"];
        pocketId.Add(Alice);
        pocketId.Add(Bob with { Groups = ["group-other"] });
        await pocketId.SyncAsync();
        await Host.Accounts.SaveSettingsAsync(s => s! with { ScimGroupId = "group-other" });
        await pocketId.SyncAsync();
        AssertClosed(User("alice").Id, AccessState.Removed);
        AssertOpen(User("bob").Id);
    }

    [Fact]
    public async Task A_group_that_is_gone_or_a_client_open_to_no_group_closes_every_linked_account()
    {
        using var pocketId = Host.NewSync();
        var local = Host.Jellyfin.Add("local");
        pocketId.Add(Alice);
        pocketId.Add(Bob);
        await pocketId.SyncAsync();
        pocketId.Allowed = [];
        await SyncAsync(pocketId);
        AssertClosed(User("alice").Id, AccessState.Removed);
        AssertClosed(User("bob").Id, AccessState.Removed);
        Assert.Equal(local, User("local"));
        Assert.Equal(ScimProblem.GroupRemoved, Host.Store.Current.Scim.LastFailure!.Problem);

        pocketId.Allowed = [PluginHost.GroupId];
        await SyncAsync(pocketId);
        AssertOpen(User("alice").Id);
        AssertOpen(User("bob").Id);
    }

    [Fact]
    public async Task Deleting_the_group_closes_accounts_also_if_the_client_is_open_to_everyone()
    {
        using var pocketId = Host.NewSync();
        pocketId.Allowed = null;
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        pocketId.Groups.Clear();
        pocketId.Add(Alice with { Groups = [] });
        Assert.Equal(["DELETE Groups/group-family 204"], await pocketId.SyncAsync());
        AssertClosed(User("alice").Id, AccessState.Removed);
    }

    [Fact]
    public async Task Users_without_groups_give_nobody_access_and_a_note()
    {
        using var pocketId = Host.NewSync();
        pocketId.SkipGroups = true;
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        await pocketId.SyncAsync();
        Assert.Empty(Host.Jellyfin.Users);
        Assert.Equal(ScimProblem.GroupsNotSent, Host.Store.Current.Scim.LastFailure!.Problem);
    }

    [Fact]
    public async Task A_group_ID_that_never_comes_is_noted()
    {
        Host.Configure(s => s with { ScimGroupId = "group-typo" });
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        Assert.Null(Host.Store.Current.Scim.LastFailure);
        await pocketId.SyncAsync();
        Assert.Equal(ScimProblem.GroupRemoved, Host.Store.Current.Scim.LastFailure!.Problem);
        Assert.Empty(Host.Jellyfin.Users);
    }

    [Fact]
    public async Task Someone_who_is_disabled_from_the_start_gets_a_closed_account()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice with { Disabled = true });
        await SyncAsync(pocketId);
        AssertClosed(User("alice").Id, AccessState.Disabled);
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        AssertOpen(User("alice").Id);
    }

    [Fact]
    public async Task A_new_name_is_stored_and_the_Jellyfin_name_stays()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var before = User("alice");
        pocketId.Add(Alice with { Username = "alice-new", FirstName = "Zoë \"<&>\" 名前", Email = null });
        Assert.Equal(["PUT Users/id-alice 200"], await SyncAsync(pocketId));
        Assert.Equal(before, Assert.Single(Host.Jellyfin.Users));
        Assert.Equal("alice-new", Host.Store.Current.LinkOf(before.Id)!.Username);
    }

    [Fact]
    public async Task What_was_sent_comes_back_unchanged()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var sent = JsonNode.Parse("""
            {"schemas":["urn:ietf:params:scim:schemas:core:2.0:User","urn:example:more"],"externalId":"id-alice","userName":"ALICE",
             "name":{"givenName":"","familyName":"O'Neil","middleName":"x"},"displayName":"","active":true,
             "emails":[{"value":"b@example.com","primary":false},{"value":"a@example.com","type":"home","primary":true}],
             "urn:example:more":{"number":1.50,"list":[null,{"a":[]}]}}
            """)!;
        await pocketId.SendAsync(HttpMethod.Put, "Users/id-alice", sent);
        await Host.RestartAsync();
        foreach (var got in new[]
        {
            (await pocketId.SendAsync(HttpMethod.Get, "Users/id-alice", null)).Body!,
            (await pocketId.SendAsync(HttpMethod.Get, "Users", null)).Body!["Resources"]![0]!.DeepClone(),
        })
        {
            Assert.Equal("id-alice", (string?)got["id"]);
            Assert.Equal(Host.PublicUrl + "/PocketId/scim/v2/Users/id-alice", (string?)got["meta"]!["location"]);
            got.AsObject().Remove("id");
            got.AsObject().Remove("meta");
            Assert.True(JsonNode.DeepEquals(sent, got), got.ToJsonString());
            Assert.Contains("1.50", got.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task An_account_disabled_by_hand_survives_every_sync()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        await DisableByHandAsync(id, true);
        foreach (var user in new[]
        {
            Alice with { FirstName = "New" }, Alice with { Disabled = true }, Alice, Alice with { Groups = [] }, Alice,
        })
        {
            pocketId.Add(user);
            await SyncAsync(pocketId);
            Assert.True(User("alice").IsDisabled);
            Assert.False(Host.Store.Current.LinkOf(id)!.DisabledByPlugin);
        }

        Assert.Equal(AccessState.Granted, Host.Store.Current.LinkOf(id)!.Access);
        await DisableByHandAsync(id, false);
        await SyncAsync(pocketId);
        AssertOpen(id);
    }

    [Fact]
    public async Task An_account_enabled_by_hand_without_access_is_closed_again()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        pocketId.Add(Alice with { Groups = [] });
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        await DisableByHandAsync(id, false);
        Host.Jellyfin.NewToken(id);
        await SyncAsync(pocketId);
        AssertClosed(id, AccessState.Removed);
        Assert.Equal(0, Host.Jellyfin.TokenCount);
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        AssertOpen(id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whoever_enables_and_disables_an_account_by_hand_owns_that_decision(bool whileStopped)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        pocketId.Add(Alice with { Disabled = true });
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Assert.True(Host.Store.Current.LinkOf(id)!.DisabledByPlugin);
        if (whileStopped)
        {
            Host.Jellyfin.Change(id, u => u with { IsDisabled = false });
            Host.Jellyfin.Change(id, u => u with { IsDisabled = true });
            await Host.RestartAsync();
        }
        else
        {
            await DisableByHandAsync(id, false);
            await DisableByHandAsync(id, true);
        }

        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        Assert.True(User("alice").IsDisabled);
        Assert.Equal(AccessState.Granted, Host.Store.Current.LinkOf(id)!.Access);
    }

    [Fact]
    public async Task Other_changes_by_hand_do_not_make_a_closed_account_theirs()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        pocketId.Add(Alice with { Disabled = true });
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        for (var i = 0; i < 5; i++)
        {
            // Such as other libraries: the page saves everything, with the account still disabled.
            await DisableByHandAsync(id, true);
        }

        Host.Jellyfin.Change(id, u => u);
        await Host.RestartAsync();
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        AssertOpen(id);
    }

    [Fact]
    public async Task An_administrator_without_access_is_signed_out_and_stays_enabled_with_a_warning()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Host.Jellyfin.Change(id, u => u with { IsAdministrator = true });
        Host.Jellyfin.NewToken(id);
        // Like the group's name in the settings. Another one is a warning of its own.
        pocketId.Groups[PluginHost.GroupId] = "Jellyfin users";
        pocketId.Add(Alice with { Groups = [] });
        await SyncAsync(pocketId);
        Assert.True(User("alice") is { IsAdministrator: true, IsDisabled: false });
        Assert.Equal(0, Host.Jellyfin.TokenCount);
        var link = Host.Store.Current.LinkOf(id)!;
        Assert.True(link is { Access: AccessState.Removed, DisabledByPlugin: false, Closing: false });

        // Signing in with a password is their way back in, so later syncs leave that session alone.
        Host.Jellyfin.NewToken(id);
        await SyncAsync(pocketId);
        Assert.Equal(1, Host.Jellyfin.TokenCount);
        var warning = Assert.Single(JsonNode.Parse(await AdminAsync(HttpMethod.Get, "warnings"))!.AsArray());
        Assert.Equal(("administratorWithoutAccess", id), ((string?)warning!["kind"], (Guid)warning["userId"]!));
        Assert.Equal(link.AdminKeptSince, Host.Store.Current.LinkOf(id)!.AdminKeptSince);

        // Someone who stops being an administrator is like everyone else.
        Host.Jellyfin.Change(id, u => u with { IsAdministrator = false });
        await SyncAsync(pocketId);
        AssertClosed(id, AccessState.Removed);
        Assert.Equal("[]", await AdminAsync(HttpMethod.Get, "warnings"));
    }

    [Fact]
    public async Task The_warning_ends_when_access_is_back()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Host.Jellyfin.Change(id, u => u with { IsAdministrator = true });
        pocketId.Add(Alice with { Disabled = true });
        await SyncAsync(pocketId);
        Assert.NotNull(Host.Store.Current.LinkOf(id)!.AdminKeptSince);
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        AssertOpen(id);
        Assert.Null(Host.Store.Current.LinkOf(id)!.AdminKeptSince);
    }

    [Fact]
    public async Task A_username_clash_holds_back_only_that_person_until_the_account_is_linked()
    {
        using var pocketId = Host.NewSync();
        var existing = Host.Jellyfin.Add("Alice");
        pocketId.Add(Alice);
        pocketId.Add(Bob);
        Assert.Equal(["POST Users 201", "POST Users 201", "POST Groups 409"], await pocketId.SyncAsync());
        AssertOpen(User("bob").Id);
        Assert.Equal(existing, Host.Jellyfin.Find(existing.Id));
        Assert.Null(Host.Store.Current.LinkOf(existing.Id));
        Assert.Equal("id-alice", Assert.Single(Host.Store.Current.Waiting).Person.Subject);
        Assert.Equal(ScimProblem.SomeoneWaits, Host.Store.Current.Scim.LastFailure!.Problem);
        Assert.Equal(["POST Users 200", "PUT Groups/group-family 409"], await pocketId.SyncAsync());

        await AdminAsync(HttpMethod.Put, "links/" + existing.Id, new { subject = "id-alice" });
        await SyncAsync(pocketId);
        Assert.Equal(AccessState.Granted, Host.Store.Current.LinkOf(existing.Id)!.Access);
        Assert.Equal(existing, Host.Jellyfin.Find(existing.Id));
        Assert.Equal(2, Host.Jellyfin.Users.Count);
    }

    [Fact]
    public async Task A_username_clash_can_be_resolved_with_another_name()
    {
        using var pocketId = Host.NewSync();
        Host.Jellyfin.Add("alice");
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        await AdminAsync(HttpMethod.Post, "waiting/create", new { subject = "id-alice", username = "alice2" });
        // Being asked long ago is not a check of access: the account opens when Pocket ID confirms it.
        Assert.True(User("alice2").IsDisabled);
        await SyncAsync(pocketId);
        AssertOpen(User("alice2").Id);
        Assert.Empty(Host.Store.Current.Waiting);
    }

    [Fact]
    public async Task Someone_who_waits_and_loses_access_does_not_wait_any_more()
    {
        using var pocketId = Host.NewSync();
        Host.Jellyfin.Add("alice");
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        pocketId.Add(Alice with { Groups = [] });
        pocketId.Add(Bob);
        await SyncAsync(pocketId);
        Assert.Empty(Host.Store.Current.Waiting);
    }

    [Fact]
    public async Task Someone_who_signed_in_first_is_recognised()
    {
        Host.Issuer.Subject = "id-alice";
        await Browser.SignInAsync();
        var user = Assert.Single(Host.Jellyfin.Users);
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        Assert.Equal(user, Assert.Single(Host.Jellyfin.Users));
        Assert.Equal(1, Host.Jellyfin.TokenCount);
        AssertOpen(user.Id);
    }

    [Theory]
    [InlineData(AccessState.Unknown)]
    [InlineData(AccessState.Granted)]
    public async Task Someone_linked_by_hand_is_recognised(AccessState access)
    {
        var existing = Host.Jellyfin.Add("someone", admin: true);
        await (access == AccessState.Granted
            ? Host.Accounts.LinkOwnAsync(
                new PocketIdIdentity(Person("id-alice"), null, null), existing.Id, Secrets.Hash(Host.Jellyfin.NewToken(existing.Id)),
                FakeJellyfin.PasswordOf("someone"), new ClientDevice("device-1", "Firefox", System.Net.IPAddress.Loopback))
            : Host.Accounts.LinkAsync(Person("id-alice"), existing.Id));
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        Assert.Equal(existing, Assert.Single(Host.Jellyfin.Users));
        AssertOpen(existing.Id);
    }

    [Fact]
    public async Task Someone_an_administrator_linked_is_not_listed_and_so_not_deleted()
    {
        var existing = Host.Jellyfin.Add("someone");
        await Host.Accounts.LinkAsync(Person("id-carol"), existing.Id);
        Host.Clock.Advance(TimeSpan.FromHours(1));
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        Assert.Equal(existing, Host.Jellyfin.Find(existing.Id));
        Assert.Equal(AccessState.Unknown, Host.Store.Current.LinkOf(existing.Id)!.Access);
    }

    [Fact]
    public async Task Someone_who_signed_in_and_lost_access_before_the_first_sync_is_closed()
    {
        Host.Issuer.Subject = "id-alice";
        await Browser.SignInAsync();
        using var pocketId = Host.NewSync();
        // Pocket ID's copy of its data may be a little older than the sign-in.
        Assert.Equal(["POST Groups 201"], await pocketId.SyncAsync());
        AssertOpen(User("alice").Id);
        Host.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Contains("DELETE Users/id-alice 204", await SyncAsync(pocketId));
        AssertClosed(User("alice").Id, AccessState.Removed);
    }

    [Fact]
    public async Task An_old_answer_from_Pocket_ID_does_not_give_access_back()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var asked = Host.Clock.GetUtcNow();
        pocketId.Add(Alice with { Groups = [] });
        await pocketId.SyncAsync();
        var old = new PocketIdIdentity(Person("id-alice"), "alice", null) { AskedAt = asked, StartedAt = asked };
        var refused = await Assert.ThrowsAsync<AccountProblemException>(() => Host.Accounts.PrepareSignInAsync(old));
        Assert.Equal(AccountProblem.AccessChanged, refused.Problem);
        AssertClosed(User("alice").Id, AccessState.Removed);

        await Host.Accounts.PrepareSignInAsync(old with { AskedAt = Host.Clock.GetUtcNow(), StartedAt = Host.Clock.GetUtcNow() });
        AssertOpen(User("alice").Id);
    }

    [Fact]
    public async Task A_sign_in_after_being_enabled_again_does_not_wait_for_the_sync()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        pocketId.Add(Alice with { Disabled = true });
        await pocketId.SyncAsync();
        Host.Issuer.Subject = "id-alice";
        await Browser.SignInAsync();
        AssertOpen(User("alice").Id);
        // It is still disabled in the copy this Pocket ID sends, so it is closed again, and not forgotten.
        Assert.Equal(["PUT Users/id-alice 200"], await SyncAsync(pocketId));
        AssertClosed(User("alice").Id, AccessState.Disabled);
    }

    [Fact]
    public async Task Another_issuer_starts_from_nothing_and_touches_nobody()
    {
        using var old = Host.NewSync();
        old.Add(Alice);
        await old.SyncAsync();
        var alice = User("alice");
        await Host.Accounts.SaveSettingsAsync(s => s! with { IssuerUrl = "https://id.example.org" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await old.SendAsync(HttpMethod.Get, "Users", null)).Status);

        Host.Clock.Advance(TimeSpan.FromHours(1));
        using var next = Host.NewSync();
        next.Add(Bob);
        await SyncAsync(next);
        Assert.Equal(["id-bob"], await ListedAsync(next));
        Assert.Equal(alice, User("alice"));
        // The same ID at the other issuer is somebody else.
        next.Add(Alice);
        Assert.Contains("PUT Groups/group-family 409", await next.SyncAsync());
        Assert.Equal(alice, User("alice"));
    }

    [Fact]
    public async Task A_second_Pocket_ID_with_the_same_token_cannot_give_access_or_do_lasting_harm()
    {
        using var real = Host.NewSync();
        real.Add(Alice);
        await real.SyncAsync();
        var id = User("alice").Id;
        using var other = new FakePocketIdSync(Host, real.Token) { Allowed = ["group-mallory"] };
        other.Groups["group-mallory"] = "Family";
        other.Add(new SyncUser("id-mallory", "mallory") { Groups = ["group-mallory"] });
        await other.SyncAsync();
        Assert.Null(Host.Jellyfin.FindByName("mallory"));
        await SyncAsync(real);
        AssertOpen(id);
    }

    [Fact]
    public async Task An_account_deleted_in_Jellyfin_is_made_again_while_the_person_has_access()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Host.Jellyfin.Delete(id);
        await SyncAsync(pocketId);
        Assert.NotEqual(id, User("alice").Id);
        AssertOpen(User("alice").Id);
    }

    [Fact]
    public async Task Unlinking_makes_the_next_sync_decide_again()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        await Host.Accounts.UnlinkAsync(User("alice").Id);
        Assert.Contains("PUT Groups/group-family 409", await pocketId.SyncAsync());
        Assert.Single(Host.Store.Current.Waiting);
        Assert.False(Assert.Single(Host.Jellyfin.Users).IsDisabled);
    }

    /// <summary>Every request of a cycle is the last one before a restart; the sync after it repairs everything.</summary>
    [Fact]
    public async Task A_restart_in_the_middle_of_a_sync_is_made_up_for_by_the_next()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Bob);
        await pocketId.SyncAsync();
        SyncUser[] cycle = [Alice, Alice with { Disabled = true }, Alice, Alice with { Groups = [] }, Alice];
        for (var stop = 1; stop <= 4; stop++)
        {
            foreach (var user in cycle)
            {
                pocketId.Add(user);
                pocketId.BeforeRequest = async number =>
                {
                    if (number == stop)
                    {
                        await Host.RestartAsync();
                        throw new IOException("Pocket ID gives up.");
                    }
                };
                try
                {
                    await pocketId.SyncAsync();
                }
                catch (IOException)
                {
                    // Some syncs have fewer requests.
                }

                pocketId.BeforeRequest = null;
                await SyncAsync(pocketId);
                var hasAccess = !user.Disabled && user.Groups.Length > 0;
                Assert.True(User("alice").IsDisabled != hasAccess, $"{stop}: {user}");
                AssertOpen(User("bob").Id);
            }
        }

        Assert.Equal(2, Host.Jellyfin.Users.Count);
    }

    [Theory]
    [InlineData("EndAllSessionsAsync")]
    [InlineData("SetDisabledAsync")]
    [InlineData("CreateAsync")]
    [InlineData("SecureNewAccountAsync")]
    [InlineData("RenameAsync")]
    public async Task A_failure_in_Jellyfin_is_an_error_and_the_next_sync_makes_up_for_it(string step)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Bob);
        await pocketId.SyncAsync();
        foreach (var restart in new[] { false, true })
        {
            foreach (var moment in new[] { "before", "after", "write" })
            {
                foreach (var user in new[] { Alice, Alice with { Disabled = true }, Alice, Alice with { Groups = [] } })
                {
                    var failed = false;
                    void Fail(string at)
                    {
                        if (at != step || failed)
                        {
                            return;
                        }

                        failed = true;
                        if (moment != "write")
                        {
                            throw new IOException("failure");
                        }

                        Host.FailWrites();
                    }

                    Host.Jellyfin.Before = moment == "before" ? Fail : null;
                    Host.Jellyfin.After = moment != "before" ? Fail : null;
                    pocketId.Add(user);
                    var sent = await pocketId.SyncAsync();
                    Host.Jellyfin.Before = Host.Jellyfin.After = null;
                    if (failed)
                    {
                        Assert.Contains(sent, s => s.EndsWith(" 500", StringComparison.Ordinal) || s.EndsWith(" 503", StringComparison.Ordinal));
                        if (moment == "write")
                        {
                            Host.AllowWrites();
                        }
                    }

                    if (restart)
                    {
                        await Host.RestartAsync();
                    }

                    await SyncAsync(pocketId);
                    var hasAccess = !user.Disabled && user.Groups.Length > 0;
                    Assert.True(User("alice").IsDisabled != hasAccess, $"{restart} {moment} {user}");
                    AssertOpen(User("bob").Id);
                }

                // The next round creates the account again.
                Host.Jellyfin.Delete(User("alice").Id);
            }
        }
    }

    [Fact]
    public async Task Syncs_and_sign_ins_at_the_same_time_make_one_account_and_end_with_what_Pocket_ID_says()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Bob);
        for (var round = 0; round < 10; round++)
        {
            pocketId.Add(round % 2 == 0 ? Alice : Alice with { Groups = [] });
            var asked = Host.Clock.GetUtcNow();
            var signIns = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
            {
                try
                {
                    var identity = new PocketIdIdentity(Person("id-alice"), "alice", null) { AskedAt = asked, StartedAt = asked };
                    var id = await Host.Accounts.PrepareSignInAsync(identity);
                    await Host.Accounts.StartSessionAsync(identity, id, new ClientDevice($"device-{i}", "x", IPAddress.Loopback));
                }
                catch (AccountProblemException)
                {
                    // Access was taken away before.
                }
            }));
            await Task.WhenAll([.. signIns, pocketId.SyncAsync()]);
            Host.Clock.Advance(TimeSpan.FromMinutes(2));
            await SyncAsync(pocketId);
            var alice = User("alice");
            Assert.Equal(round % 2 == 1, alice.IsDisabled);
            if (alice.IsDisabled)
            {
                Assert.DoesNotContain(Host.Store.Current.Sessions, s => s.UserId == alice.Id);
                Assert.Equal(0, Host.Jellyfin.TokenCount);
            }
        }

        Assert.Equal(2, Host.Jellyfin.Users.Count);
    }

    [Fact]
    public async Task Someone_who_signs_in_with_a_password_or_undoes_the_change_meanwhile_is_out_too()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        var times = 0;
        Host.Jellyfin.Before = step =>
        {
            if (step == "SetDisabledAsync")
            {
                Host.Jellyfin.NewToken(id);
            }
        };
        Host.Jellyfin.After = step =>
        {
            // As when Jellyfin saves the user for a request that was already under way.
            if (step == "SetDisabledAsync" && ++times == 1)
            {
                Host.Jellyfin.Change(id, u => u with { IsDisabled = false });
            }
        };
        pocketId.Add(Alice with { Groups = [] });
        await pocketId.SyncAsync();
        AssertClosed(id, AccessState.Removed);
        Assert.Equal(0, Host.Jellyfin.TokenCount);
        Assert.Equal(2, times);
    }

    [Theory]
    [InlineData("just before")]
    [InlineData("just after")]
    public async Task An_account_that_an_administrator_disables_in_the_same_moment_stays_disabled(string moment)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Host.Jellyfin.Before = step =>
        {
            if (moment == "just before" && step == "SetDisabledAsync")
            {
                Host.Jellyfin.Before = null;
                Host.Jellyfin.Change(id, u => u with { IsDisabled = true });
            }
        };
        Host.Jellyfin.After = step =>
        {
            if (moment == "just after" && step == "SetDisabledAsync")
            {
                Host.Jellyfin.After = null;
                Host.Jellyfin.Change(id, u => u with { IsDisabled = false });
                Host.Jellyfin.Change(id, u => u with { IsDisabled = true });
            }
        };
        pocketId.Add(Alice with { Disabled = true });
        await pocketId.SyncAsync();
        Assert.True(User("alice").IsDisabled);

        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        Assert.True(User("alice").IsDisabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Someone_enabled_again_after_a_cut_off_change_gets_in_again(bool restart)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        Host.Jellyfin.Before = _ => throw new IOException("failure");
        pocketId.Add(Alice with { Disabled = true });
        Assert.Equal(["PUT Users/id-alice 500"], await pocketId.SyncAsync());
        Host.Jellyfin.Before = null;
        if (restart)
        {
            await Host.RestartAsync();
            AssertClosed(User("alice").Id, AccessState.Disabled);
        }

        // Pocket ID never got to say that they were disabled, and now has nothing new to say by itself.
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        AssertOpen(User("alice").Id);
    }

    [Theory]
    [InlineData("EndAllSessionsAsync")]
    [InlineData("SetDisabledAsync")]
    public async Task Whoever_disables_an_account_that_could_not_be_closed_owns_that_decision(string step)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Host.Jellyfin.Before = at =>
        {
            if (at == step)
            {
                throw new IOException("failure");
            }
        };
        pocketId.Add(Alice with { Disabled = true });
        Assert.Equal(["PUT Users/id-alice 500"], await pocketId.SyncAsync());
        Host.Jellyfin.Before = null;
        Assert.False(User("alice").IsDisabled);
        await DisableByHandAsync(id, true);
        await SyncAsync(pocketId);
        Assert.True(Host.Store.Current.LinkOf(id) is { Access: AccessState.Disabled, DisabledByPlugin: false, Closing: false });
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        Assert.True(User("alice").IsDisabled);
    }

    [Fact]
    public async Task An_administrator_who_stops_being_one_before_closing_is_finished_is_closed_like_everyone()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var id = User("alice").Id;
        Host.Jellyfin.Change(id, u => u with { IsAdministrator = true });
        Host.Jellyfin.Before = _ => throw new IOException("failure");
        pocketId.Add(Alice with { Disabled = true });
        await pocketId.SyncAsync();
        Host.Jellyfin.Before = null;
        Host.Jellyfin.Change(id, u => u with { IsAdministrator = false });
        await SyncAsync(pocketId);
        AssertClosed(id, AccessState.Disabled);
        pocketId.Add(Alice);
        await SyncAsync(pocketId);
        AssertOpen(id);
    }

    [Fact]
    public async Task The_recovery_administrator_is_never_touched()
    {
        var recovery = Host.Jellyfin.Add("alice", admin: true);
        Host.Configure(s => s with { RecoveryAdminId = recovery.Id });
        var token = Host.Jellyfin.NewToken(recovery.Id);
        using var pocketId = Host.NewSync();
        foreach (var user in new[] { Alice, Alice with { Disabled = true }, Alice with { Groups = [] }, Alice })
        {
            pocketId.Add(user);
            await pocketId.SyncAsync();
        }

        Assert.Equal(recovery, Assert.Single(Host.Jellyfin.Users));
        Assert.Equal(recovery.Id, Host.Jellyfin.UserOfToken(token));
        // A linked one cannot even be saved, so nothing that follows links can reach them.
        Assert.Throws<InvalidOperationException>(() => Host.Store.Update(s => s.WithLink(new AccountLink
        {
            Person = Person("id-alice"), UserId = recovery.Id, LinkedAt = Host.Clock.GetUtcNow(),
        })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Someone_who_comes_back_by_signing_in_and_leaves_again_before_the_next_sync_is_closed(bool link)
    {
        using var pocketId = Host.NewSync();
        pocketId.Groups["group-other"] = "Other";
        pocketId.Allowed = [PluginHost.GroupId, "group-other"];
        pocketId.Add(Bob);
        pocketId.Add(Alice with { Groups = ["group-other"] });
        await pocketId.SyncAsync();

        // Pocket ID puts them into the group, they prove it to the plugin, and Pocket ID takes them out again.
        Guid id;
        if (link)
        {
            id = Host.Jellyfin.Add("alice").Id;
            await Host.Accounts.LinkOwnAsync(
                new PocketIdIdentity(Person("id-alice"), "alice", null), id, Secrets.Hash(Host.Jellyfin.NewToken(id)),
                FakeJellyfin.PasswordOf("alice"), new ClientDevice("device-1", "Firefox", System.Net.IPAddress.Loopback));
        }
        else
        {
            id = await Host.Accounts.PrepareSignInAsync(
                new PocketIdIdentity(Person("id-alice"), "alice", null) { AskedAt = Host.Clock.GetUtcNow(), StartedAt = Host.Clock.GetUtcNow() });
        }

        AssertOpen(id);
        await pocketId.SyncAsync();
        AssertClosed(id, AccessState.Removed);
        AssertOpen(User("bob").Id);
    }

    [Fact]
    public async Task Two_changes_of_the_group_at_the_same_time_do_not_mix()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        pocketId.Add(Bob);
        await pocketId.SyncAsync();
        for (var i = 0; i < 20; i++)
        {
            await Task.WhenAll(new[] { "id-alice", "id-bob" }.Select(member => pocketId.SendAsync(
                HttpMethod.Put, "Groups/" + PluginHost.GroupId, FakePocketIdSync.GroupPayload(PluginHost.GroupId, "Family", [member]))));
            Assert.NotEqual(User("alice").IsDisabled, User("bob").IsDisabled);
        }
    }

    [Fact]
    public async Task People_who_were_never_let_in_are_forgotten_after_a_while()
    {
        using var pocketId = Host.NewSync();
        pocketId.Allowed = null;
        pocketId.Add(Alice);
        pocketId.Add(Bob with { Groups = [] });
        await pocketId.SyncAsync();
        Assert.Equal(2, Host.Store.Current.Scim.Users.Length);
        pocketId.Users.Remove("id-bob");
        Host.Clock.Advance(TimeSpan.FromDays(31));
        await pocketId.SyncAsync();
        Assert.Equal("id-alice", Assert.Single(Host.Store.Current.Scim.Users).Person.Subject);
        AssertOpen(User("alice").Id);
    }

    private static async Task<List<string>> ListedAsync(FakePocketIdSync pocketId) =>
        [.. (await pocketId.SendAsync(HttpMethod.Get, "Users", null)).Body!["Resources"]!.AsArray().Select(r => (string)r!["id"]!)];

    /// <summary>Syncs, and checks that the sync after it has nothing to send.</summary>
    private static async Task<List<string>> SyncAsync(FakePocketIdSync pocketId)
    {
        var sent = await pocketId.SyncAsync();
        Assert.All(sent, s => Assert.Matches(" 20[014]$", s));
        Assert.Empty(await pocketId.SyncAsync());
        return sent;
    }

    private PersonKey Person(string subject) => new(Host.Issuer.Issuer, subject);

    private JellyfinUser User(string name) => Host.Jellyfin.FindByName(name)!;

    private void AssertOpen(Guid id)
    {
        Assert.False(Host.Jellyfin.Find(id)!.IsDisabled);
        Assert.True(Host.Store.Current.LinkOf(id) is { Access: AccessState.Granted, DisabledByPlugin: false, Closing: false });
    }

    private void AssertClosed(Guid id, AccessState access)
    {
        Assert.True(Host.Jellyfin.Find(id)!.IsDisabled);
        var link = Host.Store.Current.LinkOf(id)!;
        Assert.Equal((access, true, false), (link.Access, link.DisabledByPlugin, link.Closing));
    }

    private async Task DisableByHandAsync(Guid id, bool disabled) =>
        Assert.Equal(HttpStatusCode.NoContent, await SavePolicyAsync(id, p => p.IsDisabled = disabled));

    private async Task<string> AdminAsync(HttpMethod method, string path, object? body = null)
    {
        using var response = await Browser.SendAsync(method, "/PocketId/admin/" + path, body, PluginHost.ApiKey);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}");
        return text;
    }
}
