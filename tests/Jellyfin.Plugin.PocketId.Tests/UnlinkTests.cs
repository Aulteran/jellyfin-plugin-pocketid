using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Removing a link signs the person out everywhere, and says so if it could not yet.</summary>
public sealed class UnlinkTests : HostTest
{
    private Guid _id;

    [Fact]
    public async Task Every_session_ends_and_the_account_stays_as_it_is()
    {
        _id = Host.Jellyfin.Add("alice").Id;
        var before = Host.Jellyfin.NewToken(_id);
        await LinkAsync();
        var pocketId = (await Browser.SignInAsync())["accessToken"]!.GetValue<string>();
        var password = Host.Jellyfin.NewToken(_id);
        var other = Host.Jellyfin.NewToken(Host.Jellyfin.Add("other").Id);
        var account = Host.Jellyfin.Find(_id);

        Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync());
        Assert.All(new[] { before, pocketId, password }, t => Assert.Null(Host.Jellyfin.UserOfToken(t)));
        Assert.NotNull(Host.Jellyfin.UserOfToken(other));
        Assert.Equal(account, Host.Jellyfin.Find(_id));
        Assert.Equal(HttpStatusCode.NotFound, await UnlinkAsync());
        Assert.Empty(await WarningsAsync());
    }

    [Fact]
    public async Task An_administrator_who_removes_their_own_link_is_signed_out_too()
    {
        _id = Host.Jellyfin.Add("alice", admin: true).Id;
        await LinkAsync();
        var token = Host.Jellyfin.NewToken(_id);
        Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync(token));
        Assert.Equal(HttpStatusCode.Unauthorized, await UnlinkAsync(token));
        Assert.Empty(Host.Store.Current.Links);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sign_in_under_way_starts_no_session(bool linkedAgain)
    {
        await Browser.SignInAsync();
        _id = Assert.Single(Host.Jellyfin.Users).Id;
        var callback = await Browser.AuthorizeAsync();
        using var second = Host.NewBrowser();
        var ticket = await second.GetTicketAsync(await second.AuthorizeAsync());
        Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync());
        if (linkedAgain)
        {
            await LinkAsync();
        }

        await AssertRefusedAsync(await second.CompleteAsync(ticket), HttpStatusCode.Conflict, "access_changed");
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.Conflict, "Please start again");
        Assert.False(Host.Jellyfin.HasSessions(_id));
        Assert.Empty(Host.Store.Current.Waiting);

        if (linkedAgain)
        {
            // A new one works.
            Host.Clock.Advance(TimeSpan.FromSeconds(1));
            await Browser.SignInAsync();
        }
    }

    [Fact]
    public async Task A_request_to_link_from_before_ends_with_the_session_it_came_from()
    {
        // Somebody else began to link the account before an administrator linked it to its owner.
        _id = Host.Jellyfin.Add("alice").Id;
        var token = Host.Jellyfin.NewToken(_id);
        Host.Issuer.Subject = "somebody-else";
        var ticket = await Browser.GetTicketAsync(await AuthorizeLinkAsync(Browser, token));
        using var second = Host.NewBrowser();
        var callback = await AuthorizeLinkAsync(second, token);
        Host.Issuer.Subject = "alice";
        await LinkAsync();
        Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync());

        await AssertRefusedAsync(
            await Browser.CompleteAsync(ticket, password: FakeJellyfin.PasswordOf("alice")), HttpStatusCode.Conflict, "access_changed");
        ticket = await second.GetTicketAsync(callback);
        await AssertRefusedAsync(
            await second.CompleteAsync(ticket, password: FakeJellyfin.PasswordOf("alice")), HttpStatusCode.Conflict, "access_changed");
        Assert.Empty(Host.Store.Current.Links);
        Assert.Equal(0, Host.Jellyfin.PasswordChecks);
    }

    public enum FinishedBy
    {
        SecondTry,
        Restart,
        Sync,
        LinkingAgain,
    }

    [Theory]
    [InlineData(FinishedBy.SecondTry)]
    [InlineData(FinishedBy.Restart)]
    [InlineData(FinishedBy.Sync)]
    [InlineData(FinishedBy.LinkingAgain)]
    public async Task Sessions_that_did_not_end_are_shown_and_ended_later(FinishedBy how)
    {
        using var sync = Host.NewSync();
        await Browser.SignInAsync();
        _id = Assert.Single(Host.Jellyfin.Users).Id;
        Host.Jellyfin.NewToken(_id);
        Host.Jellyfin.Before = step => _ = step == nameof(IJellyfinServer.EndAllSessionsAsync) ? throw new IOException("crash") : 0;
        Assert.Equal(HttpStatusCode.Accepted, await UnlinkAsync());
        Assert.Empty(Host.Store.Current.Links);
        Assert.True(Host.Jellyfin.HasSessions(_id));
        Assert.Equal(["signOutPending"], await WarningsAsync());

        // As long as it does not work, nobody forgets it, and nobody gets the account together with the open sessions.
        Assert.Equal(HttpStatusCode.Accepted, await UnlinkAsync());
        await Host.RestartAsync();
        using var refused = await Browser.SendAsync(
            HttpMethod.Put, $"/PocketId/admin/links/{_id}", new { subject = "somebody-else" }, PluginHost.ApiKey);
        Assert.Equal(HttpStatusCode.InternalServerError, refused.StatusCode);
        Assert.Empty(Host.Store.Current.Links);
        Assert.Equal(["signOutPending"], await WarningsAsync());

        Host.Jellyfin.Before = null;
        switch (how)
        {
            case FinishedBy.SecondTry:
                Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync());
                break;
            case FinishedBy.Restart:
                await Host.RestartAsync();
                break;
            case FinishedBy.Sync:
                await sync.SyncAsync();
                break;
            default:
                await LinkAsync();
                break;
        }

        Assert.False(Host.Jellyfin.HasSessions(_id));
        Assert.Empty(await WarningsAsync());
        Assert.False(Host.Jellyfin.Find(_id)!.IsDisabled);

        // Once it is done, new sessions are left alone.
        Host.Jellyfin.NewToken(_id);
        await Host.RestartAsync();
        Assert.True(Host.Jellyfin.HasSessions(_id));
    }

    /// <summary>Jellyfin can put a session back that was in use while it ended.</summary>
    [Fact]
    public async Task A_session_that_comes_back_is_ended_again()
    {
        await Browser.SignInAsync();
        _id = Assert.Single(Host.Jellyfin.Users).Id;
        var times = 2;
        Host.Jellyfin.After = step => _ = step == nameof(IJellyfinServer.EndAllSessionsAsync) && times-- > 0 ? Host.Jellyfin.NewToken(_id) : null;
        Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync());
        Assert.False(Host.Jellyfin.HasSessions(_id));

        await LinkAsync();
        times = int.MaxValue;
        Assert.Equal(HttpStatusCode.Accepted, await UnlinkAsync());
        Assert.Equal(["signOutPending"], await WarningsAsync());
    }

    [Fact]
    public async Task A_removal_that_cannot_be_saved_changes_nothing()
    {
        await Browser.SignInAsync();
        _id = Assert.Single(Host.Jellyfin.Users).Id;
        Host.FailWrites();
        Assert.True((int)await UnlinkAsync() >= 500);
        Host.AllowWrites();
        Assert.True(Host.Jellyfin.HasSessions(_id));
        Assert.Single(Host.Store.Current.Links);
    }

    /// <summary>Pocket ID took the access away and Jellyfin could not disable the account. That must not get lost with the link.</summary>
    [Fact]
    public async Task An_account_that_was_being_closed_is_closed_first()
    {
        using var sync = Host.NewSync();
        sync.Add(new SyncUser("id-bob", "bob"));
        await sync.SyncAsync();
        _id = Assert.Single(Host.Jellyfin.Users).Id;
        Host.Jellyfin.Before = step => _ = step == nameof(IJellyfinServer.SetDisabledAsync) ? throw new IOException("crash") : 0;
        await Assert.ThrowsAsync<IOException>(() => Host.Accounts.ReceiveLeaverAsync(new PersonKey(Host.Issuer.Issuer, "id-bob")));
        Assert.True((int)await UnlinkAsync() >= 500);
        Assert.Single(Host.Store.Current.Links);

        Host.Jellyfin.Before = null;
        Assert.Equal(HttpStatusCode.NoContent, await UnlinkAsync());
        Assert.True(Host.Jellyfin.Find(_id)!.IsDisabled);
        Assert.Empty(Host.Store.Current.Links);
    }

    [Fact]
    public async Task A_deleted_account_leaves_no_warning()
    {
        await Browser.SignInAsync();
        _id = Assert.Single(Host.Jellyfin.Users).Id;
        Host.Jellyfin.Delete(_id);
        await Browser.SignInAsync();
        Assert.NotEqual(_id, Assert.Single(Host.Store.Current.Links).UserId);
        Assert.Empty(await WarningsAsync());
        await Host.RestartAsync();
        Assert.DoesNotContain(_id.ToString(), System.Text.Json.JsonSerializer.Serialize(Host.Store.Current), StringComparison.Ordinal);
    }

    private async Task<string> AuthorizeLinkAsync(TestBrowser browser, string token)
    {
        using var response = await browser.PostAsync("/PocketId/link", new { }, token, Host.PublicUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await browser.AuthorizeAsync("?link=true");
    }

    private async Task LinkAsync()
    {
        using var response = await Browser.SendAsync(
            HttpMethod.Put, $"/PocketId/admin/links/{_id}", new { subject = Host.Issuer.Subject }, PluginHost.ApiKey);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private async Task<HttpStatusCode> UnlinkAsync(string token = PluginHost.ApiKey)
    {
        using var response = await Browser.SendAsync(HttpMethod.Delete, $"/PocketId/admin/links/{_id}", null, token);
        return response.StatusCode;
    }

    private async Task<List<string>> WarningsAsync()
    {
        using var response = await Browser.SendAsync(HttpMethod.Get, "/PocketId/admin/warnings", null, PluginHost.ApiKey);
        // The fake Pocket ID gives the group another name than the settings do. That is not what this is about.
        return [.. JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray().Select(w => w!["kind"]!.GetValue<string>()).Where(k => k != "scimGroupLooksDifferent")];
    }
}
