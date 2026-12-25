using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Testing;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Signing in from start to finish, and everything that must stop it.</summary>
public sealed class SignInTests : HostTest
{
    private const string NotTrusted = "Not signed in";
    private const string StartAgain = "Please start again";

    [Fact]
    public async Task A_new_person_signs_in()
    {
        var answer = await Browser.SignInAsync("?returnUrl=%2Fweb%2F%23%2Fmovies");
        var user = Assert.Single(Host.Jellyfin.Users);
        Assert.Equal("alice", user.Name);
        Assert.Equal(user.Id.ToString("N"), answer["userId"]!.GetValue<string>());
        Assert.Equal(user.Id, Host.Jellyfin.UserOfToken(answer["accessToken"]!.GetValue<string>()));
        Assert.Equal("fake-server", answer["serverId"]!.GetValue<string>());
        Assert.Equal($"{Host.PublicUrl}/web/#/movies", answer["returnUrl"]!.GetValue<string>());
        var device = Assert.Single(Host.Jellyfin.Devices);
        Assert.Equal(("device-1", "Firefox", true), (device.DeviceId, device.DeviceName, IPAddress.IsLoopback(device.Address)));
        var session = Assert.Single(Host.Store.Current.Sessions);
        Assert.Equal((Host.Issuer.Subject, "sid-1"), (session.Person.Subject, session.PocketIdSessionId));

        await Browser.SignInAsync();
        Assert.Single(Host.Jellyfin.Users);
        Assert.Equal(2, Host.Store.Current.Sessions.Length);
    }

    [Fact]
    public async Task The_request_to_the_issuer_has_PKCE_state_and_nonce()
    {
        var query = QueryHelpers.ParseQuery(new Uri(await Browser.StartAsync()).Query);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(43, query["code_challenge"].ToString().Length);
        Assert.True(query["state"].ToString().Length >= 32);
        Assert.Equal(64, query["nonce"].ToString().Length);
        Assert.Equal($"{Host.PublicUrl}/PocketId/callback", query["redirect_uri"]);
        Assert.Equal("openid profile groups", query["scope"]);
        Assert.DoesNotContain(Host.Issuer.ClientSecret, query.Values.Select(v => v.ToString()));
    }

    [Fact]
    public async Task The_public_address_comes_from_the_settings_and_not_from_the_request()
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Host.PublicUrl}/PocketId/start");
        request.Headers.Host = "example.org";
        request.Headers.Add("X-Forwarded-Host", "example.org");
        using var response = await http.SendAsync(request);
        Assert.DoesNotContain("example.org", response.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SecurityAlgorithms.RsaSha256)]
    [InlineData(SecurityAlgorithms.RsaSha384)]
    [InlineData(SecurityAlgorithms.RsaSha512)]
    [InlineData(SecurityAlgorithms.RsaSsaPssSha256)]
    [InlineData(SecurityAlgorithms.RsaSsaPssSha384)]
    [InlineData(SecurityAlgorithms.RsaSsaPssSha512)]
    [InlineData(SecurityAlgorithms.EcdsaSha256)]
    [InlineData(SecurityAlgorithms.EcdsaSha384)]
    [InlineData(SecurityAlgorithms.EcdsaSha512)]
    public async Task Every_allowed_algorithm_works_and_its_signature_is_checked(string algorithm)
    {
        Host.Issuer.Algorithm = algorithm;
        await Browser.SignInAsync();
        Host.Issuer.IdTokenFlaw = TokenFlaw.WrongSignature;
        await AssertRefusedAsync(await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Forbidden, NotTrusted);
    }

    [Theory]
    [InlineData(TokenFlaw.WrongIssuer, "id_token_wrong_issuer")]
    [InlineData(TokenFlaw.WrongAudience, "id_token_wrong_audience")]
    [InlineData(TokenFlaw.SeveralAudiences, "id_token_wrong_audience")]
    [InlineData(TokenFlaw.OtherAuthorizedParty, "id_token_wrong_audience")]
    [InlineData(TokenFlaw.WrongSignature, "invalid_signature")]
    [InlineData(TokenFlaw.ChangedPayload, "invalid_signature")]
    [InlineData(TokenFlaw.NoSignature, "id_token_algorithm_not_supported")]
    [InlineData(TokenFlaw.ClientSecretSignature, "id_token_algorithm_not_supported")]
    [InlineData(TokenFlaw.PublicKeyAsSecret, "id_token_algorithm_not_supported")]
    [InlineData(TokenFlaw.UnsupportedAlgorithm, "id_token_algorithm_not_supported")]
    [InlineData(TokenFlaw.WrongType, "id_token_wrong_type")]
    [InlineData(TokenFlaw.Expired, "id_token_expired")]
    [InlineData(TokenFlaw.MissingExpiry, "id_token_expired")]
    [InlineData(TokenFlaw.WrongNonce, "id_token_wrong_nonce")]
    [InlineData(TokenFlaw.MissingNonce, "id_token_wrong_nonce")]
    [InlineData(TokenFlaw.MissingSubject, "id_token_without_sub")]
    [InlineData(TokenFlaw.NoIdToken, "id_token_missing")]
    public async Task A_bad_ID_token_is_refused_for_its_own_reason(TokenFlaw flaw, string reason)
    {
        Host.Issuer.IdTokenFlaw = flaw;
        await AssertRefusedAsync(await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Forbidden, NotTrusted);
        Assert.Contains($"refused: {reason} ", Host.Log.Text, StringComparison.Ordinal);
        AssertNothingHappened();
    }

    public static TheoryData<object?> GroupsWithoutAccess() =>
    [
        null,
        Array.Empty<string>(),
        new[] { "Jellyfin-Users" },
        new[] { "jellyfin-users " },
        new[] { "jellyfin-users-2", "jellyfin" },
        // Not lists of names.
        "jellyfin-users",
        new object[] { new[] { "jellyfin-users" } },
        new Dictionary<string, object> { ["jellyfin-users"] = true },
    ];

    [Theory]
    [MemberData(nameof(GroupsWithoutAccess))]
    public async Task Without_exactly_the_configured_group_there_is_no_access(object? groups)
    {
        Host.Issuer.Groups = groups;
        await AssertRefusedAsync(await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Forbidden, "No access");
        AssertNothingHappened();
    }

    [Fact]
    public async Task Someone_who_leaves_the_group_cannot_sign_in_again()
    {
        await Browser.SignInAsync();
        Host.Issuer.Groups = new[] { "other" };
        await AssertRefusedAsync(await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Forbidden, "No access");
        Assert.Single(Host.Store.Current.Sessions);
    }

    [Fact]
    public async Task A_new_signing_key_needs_no_restart()
    {
        await Browser.SignInAsync();
        Host.Issuer.RotateKey();
        await Browser.SignInAsync();
    }

    [Fact]
    public async Task Many_starts_ask_the_issuer_once()
    {
        await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Browser.StartAsync()));
        Assert.Equal(1, Host.Issuer.DiscoveryRequests);
    }

    [Fact]
    public async Task Callbacks_of_strangers_do_not_make_the_server_ask_for_settings_and_keys_again()
    {
        for (var i = 0; i < 20; i++)
        {
            var callback = (await Browser.AuthorizeAsync()).Replace("code=", "code=0", StringComparison.Ordinal);
            await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.Forbidden, NotTrusted);
        }

        await Browser.SignInAsync();
        Assert.Equal((1, 1), (Host.Issuer.DiscoveryRequests, Host.Issuer.KeyRequests));

        // A new key is needed only when Pocket ID itself has sent a token that it signed.
        Host.Issuer.RotateKey();
        await Browser.SignInAsync();
        await Browser.SignInAsync();
        Assert.Equal((2, 2), (Host.Issuer.DiscoveryRequests, Host.Issuer.KeyRequests));

        Host.Clock.Advance(TimeSpan.FromMinutes(10));
        await Browser.SignInAsync();
        Assert.Equal((3, 3), (Host.Issuer.DiscoveryRequests, Host.Issuer.KeyRequests));
    }

    [Fact]
    public async Task While_the_issuer_is_down_strangers_cannot_make_the_server_ask_all_the_time()
    {
        Host.Issuer.IsDown = true;
        for (var i = 0; i < 20; i++)
        {
            await AssertRefusedAsync(
                await Browser.GetAsync($"{Host.PublicUrl}/PocketId/start"), HttpStatusCode.BadGateway, "Pocket ID is not available");
        }

        Assert.Equal(1, Host.Issuer.FailedRequests);
        Host.Issuer.IsDown = false;
        Host.Clock.Advance(TimeSpan.FromSeconds(5));
        await Browser.SignInAsync();
    }

    [Fact]
    public async Task A_stranger_cannot_fill_the_log()
    {
        async Task FailAsync(Func<string, string> change)
        {
            using var response = await Browser.GetAsync(change(await Browser.AuthorizeAsync()));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        int Lines(string text) => Host.Log.Text.Split('\n').Count(l => l.Contains(text, StringComparison.Ordinal));
        for (var i = 0; i < 20; i++)
        {
            await FailAsync(c => c.Replace("code=", "code=0", StringComparison.Ordinal));
        }

        // An error in the address is not logged at all, or everybody could make as many reasons as they like.
        for (var i = 0; i < 20; i++)
        {
            await FailAsync(c => $"{c[..c.IndexOf('?', StringComparison.Ordinal)]}?error=made-up-{i}&state={QueryHelpers.ParseQuery(new Uri(c).Query)["state"]}");
        }

        Assert.DoesNotContain("made-up", Host.Log.Text, StringComparison.Ordinal);
        Assert.Equal(1, Lines("sign-in refused"));

        // Another reason is not hidden by that.
        await FailAsync(c => c + "&iss=https%3A%2F%2Fid.example.org");
        Assert.Equal((1, 1, 2), (Lines("refused: invalid_grant "), Lines("refused: callback_wrong_issuer "), Lines("sign-in refused")));
        Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await FailAsync(c => c.Replace("code=", "code=0", StringComparison.Ordinal));
        Assert.Equal(2, Lines("refused: invalid_grant "));

        Host.Jellyfin.Before = _ => throw new InvalidOperationException("detail for the log");
        for (var i = 0; i < 3; i++)
        {
            (await Browser.GetAsync(await Browser.AuthorizeAsync())).Dispose();
        }

        Assert.Equal(1, Lines("sign-in failed"));
    }

    [Fact]
    public async Task An_issuer_that_does_not_answer_gives_a_page_and_works_again_later()
    {
        var good = Host.Store.Current.Settings!;
        Host.Configure(s => s with { IssuerUrl = "http://localhost:1" });
        await AssertRefusedAsync(
            await Browser.GetAsync($"{Host.PublicUrl}/PocketId/start"), HttpStatusCode.BadGateway, "Pocket ID is not available");
        Host.Configure(_ => good);
        await Browser.SignInAsync();
    }

    [Fact]
    public async Task A_callback_works_once()
    {
        var callback = await Browser.AuthorizeAsync();
        await Browser.GetTicketAsync(callback);
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.BadRequest, StartAgain);
    }

    [Fact]
    public async Task Two_answers_for_one_start_make_one_sign_in()
    {
        // Somebody at Pocket ID can ask twice with the address of one start, and gets two good codes.
        var start = await Browser.StartAsync();
        var callbacks = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            using var authorized = await Browser.GetAsync(start);
            callbacks.Add(authorized.Headers.Location!.AbsoluteUri);
        }

        // The browser keeps the cookie, whatever it is told.
        var cookies = Browser.Cookies.GetCookieHeader(new Uri(Host.PublicUrl));
        var answers = await Task.WhenAll(callbacks.Take(5).Select(c => GetWithAsync(cookies, c)));
        Assert.Single(answers, a => a == HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.BadRequest, await GetWithAsync(cookies, callbacks[5]));
    }

    [Fact]
    public async Task Sign_ins_in_several_tabs_do_not_disturb_each_other()
    {
        var first = await Browser.AuthorizeAsync("?returnUrl=%2Fweb%2F%231");
        var second = await Browser.AuthorizeAsync("?returnUrl=%2Fweb%2F%232");
        foreach (var (callback, page) in new[] { (second, "2"), (first, "1") })
        {
            using var response = await Browser.CompleteAsync(await Browser.GetTicketAsync(callback));
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal($"{Host.PublicUrl}/web/#{page}", answer["returnUrl"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task A_browser_keeps_only_the_latest_sign_ins()
    {
        var callbacks = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            callbacks.Add(await Browser.AuthorizeAsync());
            Host.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(3, Browser.Cookies.Count);
        await AssertRefusedAsync(await Browser.GetAsync(callbacks[1]), HttpStatusCode.BadRequest, StartAgain);
        foreach (var callback in callbacks.Skip(2))
        {
            await Browser.GetTicketAsync(callback);
        }
    }

    [Fact]
    public async Task Any_number_of_starts_by_strangers_leaves_a_sign_in_alone()
    {
        var callback = await Browser.AuthorizeAsync();
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        await Parallel.ForAsync(0, 5500, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (_, cancel) =>
        {
            using var response = await http.GetAsync(new Uri($"{Host.PublicUrl}/PocketId/start"), cancel);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        });
        await Browser.GetTicketAsync(callback);
    }

    [Fact]
    public async Task What_the_browser_keeps_for_a_sign_in_is_small_unreadable_and_worthless_after_a_restart()
    {
        var path = "/web/#/" + string.Concat(Enumerable.Repeat("a&'+", 254));
        var start = await Browser.StartAsync("?returnUrl=" + Uri.EscapeDataString(path));
        var kept = Browser.Cookies.GetCookieHeader(new Uri(Host.PublicUrl));
        Assert.InRange(kept.Length, 300, 3000);
        var nonce = QueryHelpers.ParseQuery(new Uri(start).Query)["nonce"].ToString();
        var decoded = Encoding.Latin1.GetString(WebEncoders.Base64UrlDecode(kept.Split('=', 2)[1]));
        Assert.DoesNotContain(nonce, kept + decoded, StringComparison.Ordinal);
        Assert.DoesNotContain("/web/", kept + decoded, StringComparison.Ordinal);

        var answer = await Browser.SignInAsync("?returnUrl=" + Uri.EscapeDataString(path));
        Assert.Equal(Host.PublicUrl + path, answer["returnUrl"]!.GetValue<string>());
        answer = await Browser.SignInAsync("?returnUrl=" + Uri.EscapeDataString(path.Replace('a', '<')));
        Assert.Equal(Host.PublicUrl + "/web/", answer["returnUrl"]!.GetValue<string>());

        using var authorized = await Browser.GetAsync(start);
        await Host.RestartAsync();
        await AssertRefusedAsync(
            await Browser.GetAsync(authorized.Headers.Location!.AbsoluteUri), HttpStatusCode.BadRequest, StartAgain);
    }

    [Fact]
    public async Task An_old_callback_is_refused()
    {
        var callback = await Browser.AuthorizeAsync();
        Host.Clock.Advance(TimeSpan.FromMinutes(10));
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.BadRequest, StartAgain);
        AssertNothingHappened();
    }

    [Fact]
    public async Task An_altered_missing_or_repeated_state_is_refused()
    {
        foreach (var change in new Func<string, string>[]
        {
            state => $"state={(state[0] == 'A' ? 'B' : 'A')}{state[1..]}",
            state => $"state={state.ToUpperInvariant()}x",
            _ => "state=",
            _ => "other=1",
            state => $"state={state}&state={state}",
            _ => "state=" + new string('a', 5000),
        })
        {
            var callback = new Uri(await Browser.AuthorizeAsync());
            var query = QueryHelpers.ParseQuery(callback.Query);
            var address = $"{Host.PublicUrl}/PocketId/callback?code={query["code"]}&{change(query["state"].ToString())}";
            await AssertRefusedAsync(await Browser.GetAsync(address), HttpStatusCode.BadRequest, StartAgain);
        }

        AssertNothingHappened();
    }

    [Fact]
    public async Task An_altered_code_is_refused()
    {
        var callback = (await Browser.AuthorizeAsync()).Replace("code=", "code=0", StringComparison.Ordinal);
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.Forbidden, NotTrusted);
        AssertNothingHappened();
    }

    [Fact]
    public async Task A_callback_from_another_browser_is_refused()
    {
        // Login CSRF: an attacker sends a victim the end of the attacker's own sign-in.
        using var victim = Host.NewBrowser();
        await AssertRefusedAsync(
            await victim.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.BadRequest, StartAgain);

        // Also when the victim has a sign-in of their own under way.
        await victim.StartAsync();
        await AssertRefusedAsync(
            await victim.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.BadRequest, StartAgain);
        AssertNothingHappened();
    }

    [Fact]
    public async Task An_altered_cookie_is_refused()
    {
        var callback = await Browser.AuthorizeAsync();
        var cookie = Assert.Single(Browser.Cookies.GetAllCookies());
        cookie.Value = (cookie.Value[0] == 'A' ? "B" : "A") + cookie.Value[1..];
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.BadRequest, StartAgain);

        // The cookie of another attempt under the name of this one.
        var callbacks = new[] { await Browser.AuthorizeAsync(), await Browser.AuthorizeAsync() };
        var cookies = Browser.Cookies.GetAllCookies().ToList();
        (cookies[^1].Value, cookies[^2].Value) = (cookies[^2].Value, cookies[^1].Value);
        foreach (var other in callbacks)
        {
            await AssertRefusedAsync(await Browser.GetAsync(other), HttpStatusCode.BadRequest, StartAgain);
        }

        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        Browser.TicketCookie!.Value = Secrets.New();
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task A_ticket_works_once_also_when_used_many_times_at_the_same_moment()
    {
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Browser.CompleteAsync(ticket)));
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Single(Host.Jellyfin.Devices);
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
    }

    [Fact]
    public async Task An_old_altered_or_missing_ticket_is_refused()
    {
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        await AssertRefusedAsync(await Browser.CompleteAsync(Secrets.New()), HttpStatusCode.BadRequest, "expired");
        await AssertRefusedAsync(await Browser.CompleteAsync(null), HttpStatusCode.BadRequest, "expired");
        Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task A_ticket_from_another_browser_is_refused_and_used_up()
    {
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        using var other = Host.NewBrowser();
        await AssertRefusedAsync(await other.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.BadRequest, "expired");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Theory]
    [InlineData("https://example.org")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Another_site_cannot_complete_a_sign_in(string origin)
    {
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket, origin), HttpStatusCode.Forbidden, "wrong_address");
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Fact]
    public async Task Large_or_odd_requests_are_refused()
    {
        using var large = await Browser.CompleteAsync(new string('a', 5000));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        using var form = await Browser.PostAsync(
            "/PocketId/complete", new FormUrlEncodedContent([new("ticket", "a")]), null, Host.PublicUrl);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, form.StatusCode);
        await AssertRefusedAsync(
            await Browser.PostAsync(
                "/PocketId/complete", new StringContent("{", Encoding.UTF8, "application/json"), null, Host.PublicUrl),
            HttpStatusCode.BadRequest,
            "expired");

        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        await AssertRefusedAsync(
            await Browser.CompleteAsync(ticket, deviceId: "bad\r\ndevice"), HttpStatusCode.BadRequest, "bad_request");
    }

    [Fact]
    public async Task An_error_from_the_issuer_gives_a_page_that_does_not_repeat_it()
    {
        Host.Issuer.AuthorizeError = "<b>login_required</b>";
        using var response = await Browser.GetAsync(await Browser.AuthorizeAsync());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("login_required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_that_names_another_issuer_is_refused()
    {
        Host.Issuer.CallbackIssuer = Host.Issuer.Issuer;
        await Browser.SignInAsync();
        Host.Issuer.CallbackIssuer = "https://id.example.org";
        await AssertRefusedAsync(await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Forbidden, NotTrusted);
    }

    [Fact]
    public async Task New_settings_end_the_sign_ins_under_way()
    {
        var callback = await Browser.AuthorizeAsync();
        Host.Configure(s => s with { GroupName = "other" });
        await AssertRefusedAsync(await Browser.GetAsync(callback), HttpStatusCode.BadRequest, StartAgain);
    }

    [Fact]
    public async Task A_username_clash_gives_a_page_and_takes_nothing_over()
    {
        var other = Host.Jellyfin.Add("Alice", admin: true);
        await AssertRefusedAsync(
            await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Conflict, "An administrator has to help");
        Assert.Equal(other, Assert.Single(Host.Jellyfin.Users));
        Assert.Equal(Host.Issuer.Subject, Assert.Single(Host.Store.Current.Waiting).Person.Subject);
        Assert.Empty(Host.Jellyfin.Devices);
    }

    [Theory]
    [InlineData(SignInRefusal.RemoteAccess, "remote_access")]
    [InlineData(SignInRefusal.Schedule, "schedule")]
    public async Task Jellyfins_own_rules_are_explained(SignInRefusal refusal, string code)
    {
        Host.Jellyfin.Refusal = refusal;
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.Forbidden, code);
        Assert.Empty(Host.Store.Current.Sessions);
    }

    [Fact]
    public async Task An_account_disabled_between_ticket_and_session_stays_out()
    {
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        Host.Jellyfin.Change(Host.Jellyfin.Users[0].Id, u => u with { IsDisabled = true });
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.Forbidden, "account_disabled");
        await AssertRefusedAsync(
            await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.Forbidden, "Account disabled");
    }

    [Fact]
    public async Task Too_many_sessions_are_explained()
    {
        Host.Jellyfin.TooManySessions = true;
        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        await AssertRefusedAsync(await Browser.CompleteAsync(ticket), HttpStatusCode.Forbidden, "session_not_allowed");
    }

    [Fact]
    public async Task An_unexpected_failure_shows_and_logs_no_secret()
    {
        Host.Jellyfin.Before = _ => throw new InvalidOperationException("detail for the log");
        await AssertRefusedAsync(
            await Browser.GetAsync(await Browser.AuthorizeAsync()), HttpStatusCode.InternalServerError, "Something went wrong");
        Assert.Contains("detail for the log", Host.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Return_addresses_cannot_leave_Jellyfin()
    {
        foreach (var address in new[] { "https://example.org/web/", "//example.org", "/web/../../x", "/web/%2e%2e/x" })
        {
            var answer = await Browser.SignInAsync("?returnUrl=" + Uri.EscapeDataString(address));
            Assert.Equal($"{Host.PublicUrl}/web/", answer["returnUrl"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Every_answer_has_strict_headers_and_no_token_is_in_a_page_or_address()
    {
        var callback = await Browser.AuthorizeAsync();
        using var start = await Browser.GetAsync($"{Host.PublicUrl}/PocketId/start");
        using var page = await Browser.GetAsync(callback);
        using var refused = await Browser.GetAsync(callback);
        using var json = await Browser.CompleteAsync("x");
        foreach (var response in new[] { start, page, refused, json })
        {
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        }

        foreach (var response in new[] { page, refused })
        {
            var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
            Assert.StartsWith("default-src 'none'; ", policy, StringComparison.Ordinal);
            Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", policy, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_page_holds_neither_code_nor_state_nor_ID_token_and_the_log_holds_no_secret()
    {
        var start = await Browser.StartAsync();
        using var authorized = await Browser.GetAsync(start);
        var callback = authorized.Headers.Location!;
        using var response = await Browser.GetAsync(callback.AbsoluteUri);
        var page = await response.Content.ReadAsStringAsync();
        var query = QueryHelpers.ParseQuery(callback.Query);
        string[] secrets =
        [
            query["code"].ToString(), query["state"].ToString(), Assert.Single(Host.Issuer.IdTokens), Host.Issuer.ClientSecret,
            QueryHelpers.ParseQuery(new Uri(start).Query)["nonce"].ToString(),
        ];
        Assert.All(secrets, s => Assert.DoesNotContain(s, page, StringComparison.Ordinal));

        // Also after failures, which are where secrets usually leak.
        var token = (await Browser.SignInAsync())["accessToken"]!.GetValue<string>();
        foreach (var flaw in Enum.GetValues<TokenFlaw>())
        {
            Host.Issuer.IdTokenFlaw = flaw;
            (await Browser.GetAsync(await Browser.AuthorizeAsync())).Dispose();
        }

        Assert.Contains("refused", Host.Log.Text, StringComparison.Ordinal);
        Assert.All(
            [.. secrets, .. Host.Issuer.IdTokens, token, Browser.TicketCookie!.Value, Host.Issuer.Subject, "alice"],
            s => Assert.DoesNotContain(s, Host.Log.Text, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "Not set up yet")]
    [InlineData("{ damaged", "Sign-in is off")]
    [InlineData("""{"SchemaVersion":99}""", "Sign-in is off")]
    public async Task Without_usable_data_nobody_signs_in(string? state, string title)
    {
        await using var host = await PluginHost.StartAsync(setUp: false, state);
        using var browser = host.NewBrowser();
        await AssertRefusedAsync(
            await browser.GetAsync($"{host.PublicUrl}/PocketId/start"), HttpStatusCode.ServiceUnavailable, title);
        await AssertRefusedAsync(
            await browser.GetAsync($"{host.PublicUrl}/PocketId/callback?state=a&code=b"), HttpStatusCode.ServiceUnavailable, title);
        using var complete = await browser.CompleteAsync("ticket");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, complete.StatusCode);
    }

    private static async Task<HttpStatusCode> GetWithAsync(string cookies, string address)
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("Cookie", cookies);
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    private void AssertNothingHappened()
    {
        Assert.Empty(Host.Jellyfin.Users);
        Assert.Empty(Host.Store.Current.Links);
        Assert.Empty(Host.Store.Current.Waiting);
        Assert.Empty(Host.Jellyfin.Devices);
    }
}
