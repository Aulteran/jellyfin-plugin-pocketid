using System.Diagnostics;
using System.Net;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.SignOut;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Testing;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>What happens when Pocket ID says that someone signed out there.</summary>
public sealed class SignOutTests : HostTest
{
    private const string Address = "/PocketId/backchannel-logout";

    [Fact]
    public async Task Without_a_session_ID_every_session_of_the_person_ends_and_nobody_elses()
    {
        var mine = await SignInAsync();
        var user = Host.Jellyfin.UserOfToken(mine)!.Value;
        var television = Host.Jellyfin.NewToken(user);
        var other = Host.Jellyfin.NewToken(Host.Jellyfin.Add("bob").Id);
        var before = Host.Store.Current.LinkOf(user);

        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        Assert.Null(Host.Jellyfin.UserOfToken(mine));
        Assert.Null(Host.Jellyfin.UserOfToken(television));
        Assert.NotNull(Host.Jellyfin.UserOfToken(other));
        Assert.Empty(Host.Store.Current.Sessions);

        // Pocket ID sends the same token when somebody only takes back their consent. Access is a matter of SCIM.
        Assert.Equal(before, Host.Store.Current.LinkOf(user));
        Assert.False(Host.Jellyfin.Find(user)!.IsDisabled);
        await SignInAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_a_session_ID_only_the_sessions_started_from_it_end(bool withSubject)
    {
        var first = await SignInAsync("sid-1");
        var again = await SignInAsync("sid-1");
        var second = await SignInAsync("sid-2");
        var television = Host.Jellyfin.NewToken(Host.Jellyfin.UserOfToken(first)!.Value);
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(
            "sid-1", withSubject ? TokenFlaw.None : TokenFlaw.MissingSubject)));
        Assert.Null(Host.Jellyfin.UserOfToken(first));
        Assert.Null(Host.Jellyfin.UserOfToken(again));
        Assert.NotNull(Host.Jellyfin.UserOfToken(second));
        Assert.NotNull(Host.Jellyfin.UserOfToken(television));
        Assert.Equal("sid-2", Assert.Single(Host.Store.Current.Sessions).PocketIdSessionId);
    }

    [Fact]
    public async Task A_session_ID_of_another_Pocket_ID_ends_nothing()
    {
        // The address in the settings was changed, and the sessions from before go on.
        var token = await SignInAsync("sid-1");
        Host.Store.Update(s => s with
        {
            Sessions = [.. s.Sessions.Select(x => x with { Person = x.Person with { Issuer = "https://old.example.com" } })],
        });
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken("sid-1", TokenFlaw.MissingSubject)));
        Assert.NotNull(Host.Jellyfin.UserOfToken(token));
        Assert.Single(Host.Store.Current.Sessions);
    }

    [Fact]
    public async Task A_session_ID_of_somebody_else_ends_nothing()
    {
        var token = await SignInAsync("sid-1");
        Host.Issuer.Subject = "someone-else";
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken("sid-1")));
        Assert.NotNull(Host.Jellyfin.UserOfToken(token));
        Assert.Single(Host.Store.Current.Sessions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_token_with_and_one_without_a_session_ID_work_in_either_order(bool sessionFirst)
    {
        var mine = await SignInAsync("sid-1");
        var television = Host.Jellyfin.NewToken(Host.Jellyfin.UserOfToken(mine)!.Value);
        var tokens = new[] { Host.Issuer.CreateLogoutToken("sid-1"), Host.Issuer.CreateLogoutToken() };
        Assert.Equal(HttpStatusCode.OK, await SendAsync(tokens[sessionFirst ? 0 : 1]));
        Assert.Equal(!sessionFirst, Host.Jellyfin.UserOfToken(television) is null);
        Assert.Equal(HttpStatusCode.OK, await SendAsync(tokens[sessionFirst ? 1 : 0]));
        Assert.Null(Host.Jellyfin.UserOfToken(mine));
        Assert.Null(Host.Jellyfin.UserOfToken(television));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sid-1")]
    public async Task A_session_that_comes_back_is_ended_again_and_a_later_one_stays(string? sessionId)
    {
        var mine = await SignInAsync();
        var user = Host.Jellyfin.UserOfToken(mine)!.Value;
        var television = Host.Jellyfin.NewToken(user);
        Host.Clock.HoldsTimers = true;

        // The answer comes although the clock stands still, so it does not wait for the second look.
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(sessionId)));
        var later = await SignInAsync("sid-2");

        foreach (var wait in new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4) })
        {
            await WaitAsync(() => Host.Clock.Waits.Contains(wait));
            Host.Jellyfin.Restore(mine, user);
            Host.Clock.Advance(wait);
            await WaitAsync(() => Host.Jellyfin.UserOfToken(mine) is null);
        }

        Assert.Equal(user, Host.Jellyfin.UserOfToken(later));

        // Only a logout without a session ID meant the television.
        Assert.Equal(sessionId is null, Host.Jellyfin.UserOfToken(television) is null);
    }

    [Fact]
    public async Task A_session_that_comes_back_after_the_link_was_removed_is_ended_again()
    {
        var mine = await SignInAsync();
        var user = Host.Jellyfin.UserOfToken(mine)!.Value;
        Host.Clock.HoldsTimers = true;
        Assert.True(await Host.Accounts.UnlinkAsync(user));
        await WaitAsync(() => Host.Clock.Waits.Contains(TimeSpan.FromSeconds(1)));
        Host.Jellyfin.Restore(mine, user);
        Host.Clock.Advance(TimeSpan.FromSeconds(1));
        await WaitAsync(() => Host.Jellyfin.UserOfToken(mine) is null);
    }

    [Fact]
    public async Task A_second_look_that_fails_is_logged_and_the_next_one_ends_the_session()
    {
        var (jellyfin, clock, log) = (new FakeJellyfin(), new TestClock { HoldsTimers = true }, new LogCollector());
        var user = jellyfin.Add("alice").Id;
        var token = jellyfin.NewToken(user);
        using var ended = new EndedSessions(jellyfin, clock, log);
        jellyfin.Before = _ => throw new IOException("expected");
        ended.CheckLater(user, [Secrets.Hash(token)]);
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitAsync(() => log.Text.Contains("expected", StringComparison.Ordinal));
        jellyfin.Before = null;
        await WaitAsync(() => clock.Waits.Contains(TimeSpan.FromSeconds(4)));
        clock.Advance(TimeSpan.FromSeconds(4));
        await WaitAsync(() => jellyfin.UserOfToken(token) is null);
        Assert.DoesNotContain(token, log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secrets.Hash(token), log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stopping_ends_the_waiting()
    {
        var (jellyfin, clock) = (new FakeJellyfin(), new TestClock { HoldsTimers = true });
        var user = jellyfin.Add("alice").Id;
        var token = jellyfin.NewToken(user);
        var ended = new EndedSessions(jellyfin, clock, new LogCollector());
        ended.CheckLater(user, [Secrets.Hash(token)]);
        ended.Dispose();
        ended.Dispose();
        ended.CheckLater(user, [Secrets.Hash(token)]);
        clock.Advance(TimeSpan.FromMinutes(1));
        await Task.Delay(100);
        Assert.Equal(user, jellyfin.UserOfToken(token));
        Assert.Single(clock.Waits);
    }

    [Fact]
    public async Task Someone_unknown_is_a_success_with_nothing_to_do()
    {
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken("sid-9")));
        Assert.Empty(Host.Jellyfin.Users);
    }

    [Theory]
    [InlineData(TokenFlaw.WrongIssuer, "wrong_issuer")]
    [InlineData(TokenFlaw.WrongAudience, "wrong_audience")]
    [InlineData(TokenFlaw.SeveralAudiences, "wrong_audience")]
    [InlineData(TokenFlaw.WrongSignature, "wrong_signature")]
    [InlineData(TokenFlaw.ChangedPayload, "wrong_signature")]
    [InlineData(TokenFlaw.NoSignature, "wrong_algorithm")]
    [InlineData(TokenFlaw.ClientSecretSignature, "wrong_algorithm")]
    [InlineData(TokenFlaw.PublicKeyAsSecret, "wrong_algorithm")]
    [InlineData(TokenFlaw.UnsupportedAlgorithm, "wrong_algorithm")]
    [InlineData(TokenFlaw.WrongType, "wrong_type")]
    [InlineData(TokenFlaw.Expired, "expired")]
    [InlineData(TokenFlaw.MissingExpiry, "wrong_exp")]
    [InlineData(TokenFlaw.MissingSubject, "wrong_sub")]
    [InlineData(TokenFlaw.NoKeyId, "without_key_id")]
    public async Task A_bad_token_is_refused_for_its_own_reason(TokenFlaw flaw, string reason)
    {
        var session = await SignInAsync();
        await AssertRefusedAsync(Host.Issuer.CreateLogoutToken(flaw: flaw), reason);
        Assert.NotNull(Host.Jellyfin.UserOfToken(session));
    }

    public static TheoryData<string, object?, string> WrongClaims() => new()
    {
        { "events", null, "without_event" },
        { "events", "http://schemas.openid.net/event/backchannel-logout", "without_event" },
        { "events", new Dictionary<string, object> { ["http://example.com/other"] = new { } }, "without_event" },
        { "events", new Dictionary<string, object> { [FakeOidcIssuer.LogoutEvent] = true }, "without_event" },
        { "nonce", "anything", "with_nonce" },
        { "nonce", 1, "with_nonce" },
        { "jti", null, "wrong_jti" },
        { "jti", "", "wrong_jti" },
        { "jti", 5, "malformed" },
        { "jti", new string('a', 256), "wrong_jti" },
        { "iat", null, "wrong_iat" },
        { "iat", "1", "wrong_iat" },
        { "iat", TimeSpan.FromSeconds(90), "wrong_lifetime" },
        { "iat", TimeSpan.FromSeconds(-700), "wrong_lifetime" },
        { "exp", TimeSpan.FromSeconds(700), "wrong_lifetime" },
        { "exp", TimeSpan.FromSeconds(-5), "wrong_lifetime" },
        { "exp", 1e300, "malformed" },
        { "sub", "with/slash and space\n", "wrong_sub" },
        { "sub", 5, "wrong_sub" },
        // One that cannot be used must not count as none, which would end every session.
        { "sid", "", "wrong_sid" },
        { "sid", 5, "wrong_sid" },
        { "sid", new[] { "sid-1" }, "wrong_sid" },
        { "sid", new string('a', 256), "wrong_sid" },
        { "more", new string('a', 8192), "malformed" },
    };

    [Theory]
    [MemberData(nameof(WrongClaims))]
    public async Task Every_claim_is_checked(string claim, object? value, string reason)
    {
        var session = await SignInAsync();
        await AssertRefusedAsync(Host.Issuer.CreateLogoutToken(change: c => c[claim] =
            value is TimeSpan fromNow ? (DateTimeOffset.UtcNow + fromNow).ToUnixTimeSeconds() : value), reason);
        Assert.NotNull(Host.Jellyfin.UserOfToken(session));
    }

    [Fact]
    public async Task An_ID_token_is_not_a_logout_token()
    {
        var session = await SignInAsync();
        await AssertRefusedAsync(Assert.Single(Host.Issuer.IdTokens), "wrong_type");
        Assert.NotNull(Host.Jellyfin.UserOfToken(session));
    }

    [Theory]
    [InlineData(SecurityAlgorithms.RsaSha384)]
    [InlineData(SecurityAlgorithms.RsaSsaPssSha256)]
    [InlineData(SecurityAlgorithms.EcdsaSha256)]
    [InlineData(SecurityAlgorithms.EcdsaSha512)]
    public async Task Other_algorithms_work_too(string algorithm)
    {
        Host.Issuer.Algorithm = algorithm;
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(Host.Issuer.CreateLogoutToken(flaw: TokenFlaw.WrongSignature)));
    }

    [Fact]
    public async Task A_token_counts_once_as_long_as_it_is_valid()
    {
        var token = Host.Issuer.CreateLogoutToken();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(token));
        var session = await SignInAsync();
        await AssertRefusedAsync(token, "used_before");
        Assert.NotNull(Host.Jellyfin.UserOfToken(session));

        // To the last moment, and then it has expired.
        Host.Clock.Advance(TimeSpan.FromSeconds(175));
        await AssertRefusedAsync(token, "used_before");
        Host.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(token));
        Assert.NotNull(Host.Jellyfin.UserOfToken(session));
    }

    [Fact]
    public async Task The_same_token_sent_many_times_at_once_counts_once()
    {
        var token = Host.Issuer.CreateLogoutToken();
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => SendAsync(token)));
        Assert.Single(answers, HttpStatusCode.OK);
        Assert.Equal(19, answers.Count(a => a == HttpStatusCode.BadRequest));
    }

    [Theory]
    [InlineData(null, "EndAllSessionsAsync")]
    [InlineData("sid-1", "EndSessionAsync")]
    public async Task When_the_work_fails_the_same_token_works_again(string? sessionId, string step)
    {
        var session = await SignInAsync("sid-1");
        Host.Jellyfin.Before = s => throw new IOException(s == step ? "expected" : "unexpected");
        var token = Host.Issuer.CreateLogoutToken(sessionId);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(token));
        Assert.Contains("expected", Host.Log.Text, StringComparison.Ordinal);
        Host.Jellyfin.Before = null;
        Assert.Equal(HttpStatusCode.OK, await SendAsync(token));
        Assert.Null(Host.Jellyfin.UserOfToken(session));

        session = await SignInAsync("sid-2");
        Host.FailWrites();
        token = Host.Issuer.CreateLogoutToken(sessionId is null ? null : "sid-2");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(token));
        // Ended anyway. Only the note about it could not be written.
        Assert.Null(Host.Jellyfin.UserOfToken(session));
        Host.AllowWrites();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(token));
        Assert.Empty(Host.Store.Current.Sessions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sid-1")]
    public async Task A_sign_in_under_way_starts_no_session_after_a_logout(string? sessionId)
    {
        var callback = await Browser.AuthorizeAsync();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(sessionId)));
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.Conflict, "Please start again");
        Assert.Empty(Host.Jellyfin.Users);

        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(sessionId)));
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.Conflict, "access_changed");
        Assert.Equal(0, Host.Jellyfin.TokenCount);
        Assert.Empty(Host.Store.Current.Sessions);

        await Browser.SignInAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sid-1")]
    public async Task A_logout_is_remembered_as_long_as_a_sign_in_can_take(string? sessionId)
    {
        // 10 minutes at Pocket ID, and 5 on the page that asks whether to link the account.
        var identity = new PocketIdIdentity(new PersonKey(Host.Issuer.Issuer, Host.Issuer.Subject), "alice", "sid-1")
        {
            AskedAt = DateTimeOffset.MaxValue,
            StartedAt = Host.Clock.GetUtcNow(),
        };
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(sessionId)));
        Host.Clock.Advance(TimeSpan.FromMinutes(15));
        var problem = await Assert.ThrowsAsync<AccountProblemException>(() => Host.Accounts.PrepareSignInAsync(identity));
        Assert.Equal(AccountProblem.AccessChanged, problem.Problem);
    }

    [Fact]
    public async Task The_same_Pocket_ID_session_can_sign_in_again_after_a_logout()
    {
        // Somebody takes back their consent: both tokens come, and their session at Pocket ID goes on.
        await Browser.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken("sid-1")));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(null)));
        Assert.Equal(0, Host.Jellyfin.TokenCount);
        await Browser.SignInAsync();
        Assert.Equal(1, Host.Jellyfin.TokenCount);
        Assert.Single(Host.Store.Current.Sessions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sid-1")]
    public async Task A_logout_during_the_answer_of_Pocket_ID_counts_too(string? sessionId)
    {
        // The person has no account yet, so there is nobody to sign out. The plugin has to remember it all the same.
        var identity = new PocketIdIdentity(new PersonKey(Host.Issuer.Issuer, Host.Issuer.Subject), "alice", "sid-1")
        {
            AskedAt = Host.Clock.GetUtcNow(),
            StartedAt = Host.Clock.GetUtcNow(),
        };
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(sessionId)));
        var exception = await Assert.ThrowsAsync<AccountProblemException>(() => Host.Accounts.PrepareSignInAsync(identity));
        Assert.Equal(AccountProblem.AccessChanged, exception.Problem);
        Assert.Empty(Host.Jellyfin.Users);
    }

    [Fact]
    public async Task Linking_stops_after_a_logout()
    {
        var user = Host.Jellyfin.Add("someone");
        var proof = Secrets.Hash(Host.Jellyfin.NewToken(user.Id));
        var device = new ClientDevice("device-1", "Firefox", IPAddress.Loopback);
        var identity = new PocketIdIdentity(new PersonKey(Host.Issuer.Issuer, Host.Issuer.Subject), "alice", "sid-1")
        {
            AskedAt = Host.Clock.GetUtcNow(),
            StartedAt = Host.Clock.GetUtcNow(),
        };
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        await Assert.ThrowsAsync<AccountProblemException>(() => Host.Accounts.LinkOwnAsync(
            identity, user.Id, proof, FakeJellyfin.PasswordOf("someone"), device));
        Assert.Empty(Host.Store.Current.Links);
        await Host.Accounts.LinkOwnAsync(
            identity with { StartedAt = Host.Clock.GetUtcNow() }, user.Id, proof, FakeJellyfin.PasswordOf("someone"), device);
    }

    [Fact]
    public async Task Logouts_and_sign_ins_at_the_same_moment_leave_no_session()
    {
        for (var round = 0; round < 15; round++)
        {
            Host.Issuer.SessionId = $"sid-{round}";
            var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
            var logout = SendAsync(Host.Issuer.CreateLogoutToken(round % 2 == 0 ? null : $"sid-{round}"));
            using var complete = await Browser.CompleteAsync(ticket);
            Assert.Equal(HttpStatusCode.OK, await logout);
            Assert.Equal(0, Host.Jellyfin.TokenCount);
        }
    }

    [Fact]
    public async Task Wrong_tokens_do_not_make_the_plugin_ask_Pocket_ID()
    {
        foreach (var flaw in new[] { TokenFlaw.WrongIssuer, TokenFlaw.NoSignature, TokenFlaw.WrongType, TokenFlaw.Expired, TokenFlaw.NoKeyId })
        {
            await SendAsync(Host.Issuer.CreateLogoutToken(flaw: flaw));
        }

        Assert.Equal(0, Host.Issuer.KeyRequests);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => SendAsync(
            Host.Issuer.CreateLogoutToken(flaw: i % 2 == 0 ? TokenFlaw.WrongSignature : TokenFlaw.UnknownKey))));
        Assert.Equal(1, Host.Issuer.KeyRequests);
    }

    /// <summary>The library checks again what the plugin has checked itself before, so that a mistake in one is not enough.</summary>
    [Fact]
    public async Task The_check_of_the_signature_accepts_only_a_logout_token_for_this_client()
    {
        var keys = new JsonWebKeySet(Host.Issuer.Jwks).GetSigningKeys();
        Task<bool> CheckAsync(string token) => LogoutTokenReader.IsSignedAsync(token, Host.Issuer.Issuer, Host.Issuer.ClientId, keys);
        Assert.True(await CheckAsync(Host.Issuer.CreateLogoutToken("sid-1")));
        Assert.False(await CheckAsync(Host.Issuer.CreateIdToken()));
        foreach (var flaw in new[]
        {
            TokenFlaw.WrongType, TokenFlaw.WrongIssuer, TokenFlaw.WrongAudience, TokenFlaw.WrongSignature, TokenFlaw.NoSignature,
            TokenFlaw.ClientSecretSignature, TokenFlaw.PublicKeyAsSecret,
        })
        {
            Assert.False(await CheckAsync(Host.Issuer.CreateLogoutToken(flaw: flaw)), flaw.ToString());
        }
    }

    [Fact]
    public async Task A_new_key_is_found_and_unknown_ones_cost_little()
    {
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        Host.Issuer.RotateKey();
        // Pocket ID could have changed its key since the last look a moment ago, so it is to try again.
        var token = Host.Issuer.CreateLogoutToken();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(token));
        Assert.Equal(1, Host.Issuer.KeyRequests);
        Host.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(token));
        Assert.Equal(2, Host.Issuer.KeyRequests);

        Host.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(Host.Issuer.CreateLogoutToken(flaw: TokenFlaw.UnknownKey)));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(Host.Issuer.CreateLogoutToken(flaw: TokenFlaw.UnknownKey)));
        Assert.Equal(3, Host.Issuer.KeyRequests);
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        Assert.Equal(3, Host.Issuer.KeyRequests);
    }

    [Fact]
    public async Task A_key_that_Pocket_ID_takes_back_stops_working()
    {
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken()));
        Host.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(Host.Issuer.CreateLogoutToken(change: Now)));
        Assert.Equal(2, Host.Issuer.KeyRequests);
    }

    [Fact]
    public async Task When_the_keys_cannot_be_read_Pocket_ID_is_to_try_again()
    {
        Host.Issuer.IsDown = true;
        var token = Host.Issuer.CreateLogoutToken();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(token));
        Host.Issuer.IsDown = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await SendAsync(token));
        Host.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(token));
    }

    [Fact]
    public async Task Without_settings_or_data_Pocket_ID_is_to_try_again()
    {
        await using var empty = await PluginHost.StartAsync(setUp: false);
        await using var damaged = await PluginHost.StartAsync(setUp: false, "{");
        foreach (var host in new[] { empty, damaged })
        {
            using var browser = host.NewBrowser();
            using var response = await PostAsync(browser, new FormUrlEncodedContent([new("logout_token", "a.b.c")]));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }

        // Expected, so one line a minute and no stack trace each time.
        Assert.Contains("not_set_up", empty.Log.Text, StringComparison.Ordinal);
        Assert.Contains("stored_data_unavailable", damaged.Log.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task When_there_is_no_room_to_remember_a_logout_it_works_and_Pocket_ID_is_to_try_again(bool byToken)
    {
        var session = await SignInAsync();
        var now = Host.Clock.GetUtcNow();
        for (var i = 0; i < 10_000; i++)
        {
            // Fills either the memory of tokens or that of people. What has expired is forgotten.
            await Host.Accounts.SignOutAsync(new PocketIdLogout(
                Host.Issuer.Issuer, byToken ? "someone" : $"someone-{i}", null, $"token-{i}", byToken ? now.AddHours(1) : now));
        }

        var problem = await Assert.ThrowsAsync<LogoutUnavailableException>(() => Host.Accounts.SignOutAsync(
            new PocketIdLogout(Host.Issuer.Issuer, Host.Issuer.Subject, null, "one-more", now.AddHours(1))));
        Assert.Equal("too_many", problem.Message);
        Assert.Null(Host.Jellyfin.UserOfToken(session));
    }

    [Fact]
    public async Task Odd_requests_are_refused_and_answers_say_nothing()
    {
        var token = Host.Issuer.CreateLogoutToken();
        foreach (var content in new HttpContent[]
        {
            new FormUrlEncodedContent([]),
            new FormUrlEncodedContent([new("other", token)]),
            new FormUrlEncodedContent([new("logout_token", "")]),
            new FormUrlEncodedContent([new("logout_token", "a.b.c")]),
            new FormUrlEncodedContent([new("logout_token", token), new("logout_token", token)]),
            new FormUrlEncodedContent([new("logout_token", new string('a', 9000))]),
        })
        {
            using var response = await PostAsync(Browser, content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("""{"error":"invalid_request"}""", await response.Content.ReadAsStringAsync());
        }

        using var large = await PostAsync(Browser, new FormUrlEncodedContent([new("logout_token", token), new("x", new string('a', 20000))]));
        Assert.True((int)large.StatusCode is 400 or 413, large.StatusCode.ToString());
        using var json = await PostAsync(Browser, new StringContent($$"""{"logout_token":"{{token}}"}""", null, "application/json"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, json.StatusCode);
        using var query = await PostAsync(Browser, new FormUrlEncodedContent([]), "?logout_token=" + token);
        Assert.Equal(HttpStatusCode.BadRequest, query.StatusCode);

        // None of them has used the token up.
        using var good = await PostAsync(Browser, new FormUrlEncodedContent([new("logout_token", token)]));
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.True(good.Headers.CacheControl!.NoStore);
        Assert.Empty(await good.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_log_holds_no_token_and_a_flood_writes_one_line_a_minute()
    {
        await SignInAsync("sid-in-the-log");
        var tokens = Enumerable.Range(0, 20).Select(i => Host.Issuer.CreateLogoutToken(
            "sid-in-the-log", i == 19 ? TokenFlaw.None : TokenFlaw.WrongSignature)).ToList();
        foreach (var token in tokens)
        {
            await SendAsync(token);
        }

        Assert.Equal(1, Count("A logout request was refused"));
        Assert.Equal(1, Count("signed out at Pocket ID"));
        Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await SendAsync("a.b.c");
        Assert.Equal(2, Count("A logout request was refused"));
        foreach (var secret in tokens.SelectMany(t => t.Split('.')).Append("sid-in-the-log").Append(Host.Issuer.Subject))
        {
            Assert.DoesNotContain(secret, Host.Log.Text, StringComparison.Ordinal);
        }

        int Count(string text) => Host.Log.Text.Split(text).Length - 1;
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done(); await Task.Delay(10))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "It did not happen within 10 seconds.");
        }
    }

    private static Task<HttpResponseMessage> PostAsync(TestBrowser browser, HttpContent content, string query = "") =>
        browser.SendAsync(HttpMethod.Post, Address + query, content, null);

    private void Now(Dictionary<string, object?> claims)
    {
        claims["iat"] = Host.Clock.GetUtcNow().ToUnixTimeSeconds();
        claims["exp"] = Host.Clock.GetUtcNow().ToUnixTimeSeconds() + 120;
    }

    private async Task<string> SignInAsync(string sessionId = "sid-1")
    {
        Host.Issuer.SessionId = sessionId;
        return (await Browser.SignInAsync())["accessToken"]!.GetValue<string>();
    }

    private async Task<HttpStatusCode> SendAsync(string token)
    {
        using var response = await PostAsync(Browser, new FormUrlEncodedContent([new("logout_token", token)]));
        return response.StatusCode;
    }

    private async Task AssertRefusedAsync(string token, string reason)
    {
        var line = $"A logout request was refused: {reason}.";
        var before = Host.Log.Text.Split(line).Length;
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(token));
        Assert.Equal(before + 1, Host.Log.Text.Split(line).Length);
    }
}
