using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Refusing passwords, and giving every account back what it had.</summary>
public sealed class PasswordTests : HostTest
{
    private const string Refusing = RefusingAuthenticationProvider.Id;
    private const string Jellyfins = RefusingAuthenticationProvider.JellyfinId;

    private readonly Dictionary<string, JellyfinUser> _people = [];

    [Fact]
    public async Task Refused_for_everyone_but_the_recovery_administrator_and_undone_exactly()
    {
        AddPeople();
        var before = Host.Jellyfin.Users.ToHashSet();
        var answer = await PutAsync("RefuseEveryone");
        Assert.Equal("""{"mode":"RefuseEveryone","selected":[],"pending":[]}""", answer);
        AssertOnlyRecoveryIsOpen();

        await Host.RestartAsync();
        AssertOnlyRecoveryIsOpen();
        // Twice, so that what the first round saved is not replaced by the plugin's own provider.
        await PutAsync("RefuseEveryone");
        await PutAsync("Allow");
        Assert.True(before.SetEquals(Host.Jellyfin.Users));
        Assert.Empty(Host.Store.Current.Passwords.Refused);
    }

    [Fact]
    public async Task Refused_for_selected_people_only()
    {
        AddPeople();
        var before = Host.Jellyfin.Users.ToHashSet();
        await PutAsync("RefuseSelected", [Id("admin"), Id("directory")]);
        Assert.Equal(["admin", "directory"], RefusedNames());

        await PutAsync("RefuseSelected", [Id("directory"), Id("open")]);
        Assert.Equal(["directory", "open"], RefusedNames());

        // The selection is kept for later.
        await PutAsync("Allow");
        Assert.True(before.SetEquals(Host.Jellyfin.Users));
        await PutAsync("RefuseEveryone");
        await PutAsync("RefuseSelected");
        Assert.Equal(["directory", "open"], RefusedNames());
        await PutAsync("RefuseSelected", []);
        Assert.True(before.SetEquals(Host.Jellyfin.Users));
    }

    [Theory]
    [InlineData("nobody")]
    [InlineData("disabled")]
    [InlineData("demoted")]
    [InlineData("without password")]
    [InlineData("with another provider")]
    public async Task Nothing_is_refused_without_a_usable_recovery_administrator(string problem)
    {
        AddPeople();
        if (problem == "nobody")
        {
            Host.Configure(s => s with { RecoveryAdminId = null });
        }

        Host.Jellyfin.Change(Id("recovery"), u => problem switch
        {
            "disabled" => u with { IsDisabled = true },
            "demoted" => u with { IsAdministrator = false },
            "without password" => u with { HasPassword = false },
            "with another provider" => u with { PasswordProviderId = "directory" },
            _ => u,
        });
        var before = Host.Jellyfin.Users.ToHashSet();
        foreach (var mode in new[] { "RefuseSelected", "RefuseEveryone" })
        {
            var (status, body) = await SendAsync("PUT", "passwords", new { mode, selected = new[] { Id("admin") } });
            Assert.Equal(problem == "nobody" ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest, status);
            Assert.Contains(problem == "nobody" ? "no_recovery_admin" : "not_suitable_for_recovery", body, StringComparison.Ordinal);
        }

        Assert.True(before.SetEquals(Host.Jellyfin.Users));
        Assert.Equal(PasswordMode.Allow, Host.Store.Current.Passwords.Mode);
        await PutAsync("Allow");
    }

    [Fact]
    public async Task Odd_requests_change_nothing()
    {
        AddPeople();
        foreach (var body in new object[]
        {
            new { }, new { mode = "refuseeveryone" }, new { mode = "2" }, new { mode = "Allow,RefuseEveryone" }, new { mode = 2 },
            new { mode = "RefuseSelected", selected = new[] { "x" } },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("PUT", "passwords", body)).Status);
        }

        var unknown = await SendAsync("PUT", "passwords", new { mode = "RefuseSelected", selected = new[] { Guid.NewGuid() } });
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal(PasswordMode.Allow, Host.Store.Current.Passwords.Mode);

        // Someone selected who was deleted since does not get in the way.
        await PutAsync("RefuseSelected", [Id("admin"), Id("open")]);
        Host.Jellyfin.Delete(Id("admin"));
        await PutAsync("RefuseSelected", [Id("admin"), Id("open")]);
        await PutAsync("Allow");
        Assert.Empty(Host.Store.Current.Passwords.Refused);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_crash_after_any_step_is_finished_after_the_restart(bool isUndone)
    {
        AddPeople();
        var before = Host.Jellyfin.Users.ToHashSet();
        for (var crashAt = 0; crashAt < before.Count - 1; crashAt++)
        {
            foreach (var isAfter in new[] { false, true })
            {
                if (isUndone)
                {
                    await PutAsync("RefuseEveryone");
                }

                var step = 0;
                Action<string> crash = _ =>
                {
                    if (step++ >= crashAt)
                    {
                        throw new IOException("crash");
                    }
                };
                Host.Jellyfin.Before = isAfter ? null : crash;
                Host.Jellyfin.After = isAfter ? crash : null;
                await PutAsync(isUndone ? "Allow" : "RefuseEveryone");
                Host.Jellyfin.Before = Host.Jellyfin.After = null;

                await Host.RestartAsync();
                Assert.Empty(Host.Accounts.FindPasswordsPending());
                if (!isUndone)
                {
                    AssertOnlyRecoveryIsOpen();
                    await PutAsync("Allow");
                }

                Assert.True(before.SetEquals(Host.Jellyfin.Users));
            }
        }
    }

    [Theory]
    [InlineData("RefuseEveryone")]
    [InlineData("Allow")]
    public async Task One_account_that_fails_stops_no_other_and_is_reported_and_tried_again(string mode)
    {
        AddPeople();
        var before = Host.Jellyfin.Users.ToHashSet();
        if (mode == "Allow")
        {
            await PutAsync("RefuseEveryone");
        }

        Host.Jellyfin.Before = step =>
        {
            if (step == "SetPasswordProviderAsync admin")
            {
                throw new IOException("only this one");
            }
        };
        var answer = JsonNode.Parse(await PutAsync(mode))!;
        Assert.Equal(Id("admin"), Assert.Single(answer["pending"]!.AsArray())!.GetValue<Guid>());
        Assert.Contains(await WarningsAsync(), w => w == ("passwordSettingPending", Id("admin")));
        Assert.Contains("only this one", Host.Log.Text, StringComparison.Ordinal);
        Assert.Equal(mode == "Allow" ? ["admin"] : ["directory", "none", "open", "ordinary"], RefusedNames());

        // Whoever cannot be changed cannot use a password meanwhile either.
        Assert.Equal(mode == "Allow" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, await SignInAsync("ADMIN"));
        Assert.Equal(mode == "Allow" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, await SignInAsync(Id("admin")));
        Assert.Equal(HttpStatusCode.OK, await SignInAsync("recovery"));

        Host.Jellyfin.Before = null;
        using var pocketId = Host.NewSync();
        await pocketId.SyncAsync();
        Assert.Empty(Host.Accounts.FindPasswordsPending());
        await PutAsync("Allow");
        Assert.True(before.SetEquals(Host.Jellyfin.Users));
    }

    [Fact]
    public async Task When_the_intention_cannot_be_saved_nothing_changes()
    {
        AddPeople();
        var before = Host.Jellyfin.Users.ToHashSet();
        Host.FailWrites();
        await Assert.ThrowsAnyAsync<Exception>(() => Host.Accounts.SetPasswordsAsync(PasswordMode.RefuseEveryone, null));
        Host.AllowWrites();
        Assert.True(before.SetEquals(Host.Jellyfin.Users));
        Assert.Equal(PasswordMode.Allow, Host.Store.Current.Passwords.Mode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_older_copy_that_Jellyfin_saves_at_the_same_moment_does_not_win(bool isUndone)
    {
        AddPeople();
        var user = _people["ordinary"];
        if (isUndone)
        {
            await PutAsync("RefuseEveryone");
        }

        var old = Host.Jellyfin.Find(user.Id)!;
        var left = 2;
        Host.Jellyfin.After = step =>
        {
            if (step == "SetPasswordProviderAsync ordinary" && left-- > 0)
            {
                Host.Jellyfin.Set(user.Id, _ => old);
            }
        };
        await PutAsync(isUndone ? "Allow" : "RefuseEveryone");
        Assert.Equal(isUndone ? Jellyfins : Refusing, Host.Jellyfin.Find(user.Id)!.PasswordProviderId);

        // And if it wins every time, it is not taken for done.
        left = int.MaxValue;
        old = Host.Jellyfin.Find(user.Id)!;
        var answer = JsonNode.Parse(await PutAsync(isUndone ? "RefuseEveryone" : "Allow"))!;
        Assert.Equal(user.Id, Assert.Single(answer["pending"]!.AsArray())!.GetValue<Guid>());
    }

    [Fact]
    public async Task An_old_copy_saved_later_is_noticed_before_a_password_is_checked()
    {
        AddPeople();
        await PutAsync("RefuseEveryone");
        foreach (var signIn in new Func<Task<HttpStatusCode>>[] { () => SignInAsync("ordinary"), () => SignInAsync(Id("ordinary")) })
        {
            Host.Jellyfin.Set(Id("ordinary"), _ => _people["ordinary"]);
            Assert.Equal(HttpStatusCode.Unauthorized, await signIn());
            Assert.Equal(Refusing, Host.Jellyfin.Find(Id("ordinary"))!.PasswordProviderId);
        }

        Assert.Equal(HttpStatusCode.OK, await SignInAsync("recovery"));
    }

    [Fact]
    public async Task Accounts_made_later_are_refused_and_never_become_open()
    {
        AddPeople();
        await PutAsync("RefuseEveryone");
        foreach (var password in new[] { true, false })
        {
            using var made = await Browser.SendAsync(HttpMethod.Post, $"/Users/New?name=new-{password}&password={password}", null, null);
            Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        }

        var ticket = await Browser.GetTicketAsync(await Browser.AuthorizeAsync());
        AssertOnlyRecoveryIsOpen();
        Assert.Contains("alice", RefusedNames());
        (await Browser.CompleteAsync(ticket)).Dispose();

        await PutAsync("Allow");
        foreach (var name in new[] { "new-True", "new-False", "alice" })
        {
            Assert.True(Host.Jellyfin.FindByName(name) is { HasPassword: true, PasswordProviderId: Jellyfins });
        }
    }

    [Fact]
    public async Task The_password_of_a_new_account_is_refused_before_the_account_can_be_used()
    {
        AddPeople();
        await PutAsync("RefuseEveryone");
        var wasRefused = false;
        Host.Jellyfin.Before = step =>
        {
            if (step == "SetDisabledAsync")
            {
                wasRefused = Host.Jellyfin.FindByName("alice")!.PasswordProviderId == Refusing;
            }
        };
        await Browser.SignInAsync();
        Assert.True(wasRefused);
    }

    [Fact]
    public async Task An_account_whose_password_went_missing_does_not_come_back_open()
    {
        AddPeople();
        await PutAsync("RefuseEveryone");
        Host.Jellyfin.Set(Id("ordinary"), u => u with { HasPassword = false });
        await PutAsync("Allow");
        Assert.True(Host.Jellyfin.Find(Id("ordinary"))!.HasPassword);
        // This one had none before.
        Assert.False(Host.Jellyfin.Find(Id("open"))!.HasPassword);
    }

    [Fact]
    public async Task A_change_by_hand_is_refused_again_and_remembered()
    {
        AddPeople();
        await PutAsync("RefuseSelected", [Id("ordinary")]);
        Assert.Equal(HttpStatusCode.NoContent, await SavePolicyAsync(Id("ordinary"), p => p.AuthenticationProviderId = "directory"));
        Assert.Equal(["ordinary"], RefusedNames());
        await PutAsync("Allow");
        Assert.Equal("directory", Host.Jellyfin.Find(Id("ordinary"))!.PasswordProviderId);
    }

    [Fact]
    public async Task An_account_refused_outside_the_setting_stays_so_until_the_setting_is_saved()
    {
        // An old page saved after passwords were allowed again, or the plugin's data was lost.
        AddPeople();
        Assert.Equal(HttpStatusCode.NoContent, await SavePolicyAsync(Id("open"), p => p.AuthenticationProviderId = Refusing));
        await Host.RestartAsync();
        Assert.Equal(["open"], RefusedNames());
        Assert.Equal(("passwordRefusedOutsideSetting", Id("open")), Assert.Single(await WarningsAsync()));

        await PutAsync("Allow");
        // Nobody knows any more that it had no password. So it gets one that nobody knows.
        Assert.True(Host.Jellyfin.Find(Id("open")) is { HasPassword: true, PasswordProviderId: Jellyfins });
        Assert.Empty(await WarningsAsync());
    }

    [Fact]
    public async Task The_recovery_administrator_cannot_be_lost_while_passwords_are_refused()
    {
        AddPeople();
        var id = Id("recovery");
        await PutAsync("RefuseSelected", []);
        foreach (var change in new Action<MediaBrowser.Model.Users.UserPolicy>[]
        {
            p => p.IsAdministrator = false, p => p.IsDisabled = true, p => p.AuthenticationProviderId = "directory",
            p => p.AuthenticationProviderId = Refusing, p => p.AuthenticationProviderId = null!,
        })
        {
            Assert.Contains(await SavePolicyAsync(id, change), new[] { HttpStatusCode.Conflict, HttpStatusCode.BadRequest });
        }

        using (var deleted = await Browser.SendAsync(HttpMethod.Delete, $"/Users/{id}", null, null))
        {
            await AssertRefusedAsync(deleted, HttpStatusCode.Conflict, "recovery_admin_needed");
        }

        Assert.Equal(_people["recovery"], Host.Jellyfin.Find(id));
        await Assert.ThrowsAsync<AccountProblemException>(() => Host.Accounts.LinkAsync(new PersonKey(Host.Issuer.Issuer, "x"), id));

        // Everything else about them, and everybody else, can be changed.
        Assert.Equal(HttpStatusCode.NoContent, await SavePolicyAsync(id, p => p.EnableMediaPlayback = false));
        Assert.Equal(HttpStatusCode.NoContent, await SavePolicyAsync(Id("admin"), p => p.IsAdministrator = false));
        await PutAsync("Allow");
        Assert.Equal(HttpStatusCode.NoContent, await SavePolicyAsync(id, p => p.IsAdministrator = false));
    }

    [Theory]
    [InlineData("Allow")]
    [InlineData("RefuseEveryone")]
    public async Task What_can_shut_the_recovery_administrator_out_is_said_and_not_refused(string mode)
    {
        AddPeople();
        Host.Jellyfin.Limits = new SignInLimits(5, false, true, false);
        await PutAsync(mode);
        Assert.Equal(mode, JsonNode.Parse((await SendAsync("GET", "passwords")).Body)!["mode"]!.GetValue<string>());
        var warnings = JsonNode.Parse((await SendAsync("GET", "warnings")).Body)!.AsArray();
        Assert.Equal(
            ["recoveryAdministratorClosedNow ", "recoveryAdministratorLockout 5", "recoveryAdministratorNoRemoteAccess "],
            warnings.Select(w => $"{Text(w!["kind"])} {Text(w["detail"])}").Order());
        Assert.All(warnings, w => Assert.Equal(Id("recovery"), w!["userId"]!.GetValue<Guid>()));

        Host.Jellyfin.Limits = new SignInLimits(null, true, true, true);
        Assert.Equal(("recoveryAdministratorSchedule", Id("recovery")), Assert.Single(await WarningsAsync()));
        Host.Jellyfin.Limits = new SignInLimits(null, true, false, true);
        Assert.Empty(await WarningsAsync());
    }

    [Fact]
    public async Task If_the_recovery_administrator_is_lost_all_the_same_passwords_stay_refused_with_a_warning()
    {
        AddPeople();
        await PutAsync("RefuseEveryone");
        Assert.Empty(await WarningsAsync());
        Host.Jellyfin.Change(Id("recovery"), u => u with { IsDisabled = true });
        Assert.Equal(("recoveryAdministratorUnusable", Id("recovery")), Assert.Single(await WarningsAsync()));
        await Host.RestartAsync();
        Assert.Equal(5, RefusedNames().Count());
        Assert.True(Host.Jellyfin.Find(Id("recovery"))!.IsDisabled);

        // Another administrator, signed in without a password, can choose a new one.
        await ChooseRecoveryAsync(Id("admin"));
        Assert.Empty(await WarningsAsync());
        Assert.Equal(HttpStatusCode.OK, await SignInAsync("admin"));
    }

    [Fact]
    public async Task A_new_recovery_administrator_gets_their_password_back_before_the_old_one_loses_it()
    {
        AddPeople();
        await PutAsync("RefuseEveryone");
        var steps = new List<string>();
        Host.Jellyfin.After = step => steps.Add($"{step}: {string.Join(' ', Host.Jellyfin.Users.Where(u => u.PasswordProviderId == Jellyfins).Select(u => u.Name).Order())}");
        await ChooseRecoveryAsync(Id("admin"));
        Assert.Equal(["SetPasswordProviderAsync admin: admin recovery", "SetPasswordProviderAsync recovery: admin"], steps);

        // Somebody who could not sign in with a password in an emergency is not accepted.
        foreach (var name in new[] { "ordinary", "open", "directory" })
        {
            await Assert.ThrowsAsync<AccountProblemException>(() => ChooseRecoveryAsync(Id(name)));
        }

        Host.Jellyfin.After = null;
        await PutAsync("Allow");
        Assert.Equal(_people["recovery"], Host.Jellyfin.Find(Id("recovery")));
        Assert.Equal(_people["admin"], Host.Jellyfin.Find(Id("admin")));
    }

    [Fact]
    public async Task A_selected_person_who_becomes_the_recovery_administrator_can_use_a_password()
    {
        AddPeople();
        await PutAsync("RefuseSelected", [Id("admin"), Id("recovery")]);
        Assert.Equal(["admin"], RefusedNames());
        await ChooseRecoveryAsync(Id("admin"));
        Assert.Equal(["recovery"], RefusedNames());
    }

    [Theory]
    [InlineData("Allow", true)]
    [InlineData("RefuseSelected", true)]
    [InlineData("RefuseEveryone", false)]
    public async Task An_administrator_who_lost_access_keeps_a_password_only_if_the_setting_allows_it(string mode, bool isOpen)
    {
        AddPeople();
        await PutAsync(mode);
        await Host.Accounts.LinkAsync(new PersonKey(Host.Issuer.Issuer, "id-admin"), Id("admin"));
        await Host.Accounts.ReceiveLeaverAsync(new PersonKey(Host.Issuer.Issuer, "id-admin"));
        Assert.False(Host.Jellyfin.Find(Id("admin"))!.IsDisabled);
        Assert.Equal(isOpen, await SignInAsync("admin") == HttpStatusCode.OK);
        await PutAsync("RefuseSelected", [Id("admin")]);
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync("admin"));
    }

    [Fact]
    public async Task Refusing_does_not_look_like_a_change_by_hand()
    {
        AddPeople();
        using var pocketId = Host.NewSync();
        var alice = new SyncUser("id-alice", "alice");
        pocketId.Add(alice);
        await SyncAsync();
        var id = Host.Jellyfin.FindByName("alice")!.Id;
        pocketId.Users.Remove(alice.Id);
        await SyncAsync();
        Assert.True(Host.Jellyfin.Find(id)!.IsDisabled);
        await PutAsync("RefuseEveryone");
        await PutAsync("Allow");
        await PutAsync("RefuseEveryone");
        pocketId.Add(alice);
        await SyncAsync();
        Assert.True(Host.Jellyfin.Find(id) is { IsDisabled: false, PasswordProviderId: Refusing });

        // Locked by Jellyfin after wrong passwords, when they were allowed: nobody but an administrator undoes that.
        await PutAsync("Allow");
        Host.Jellyfin.Change(id, u => u with { IsDisabled = true });
        await SyncAsync();
        await PutAsync("RefuseEveryone");
        await SyncAsync();
        Assert.True(Host.Jellyfin.Find(id)!.IsDisabled);

        async Task SyncAsync()
        {
            await pocketId.SyncAsync();
            Host.Clock.Advance(TimeSpan.FromMinutes(5));
        }
    }

    [Fact]
    public async Task Settings_and_logouts_are_not_kept_waiting()
    {
        for (var i = 0; i < 20; i++)
        {
            Host.Jellyfin.Add($"user-{i}");
        }

        AddPeople();
        await Browser.SignInAsync();
        var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        Host.Jellyfin.Before = step =>
        {
            order.Enqueue(step);
            first.TrySetResult();
            Assert.True(gate.Wait(TimeSpan.FromSeconds(60)));
        };
        var all = Host.Accounts.SetPasswordsAsync(PasswordMode.RefuseEveryone, null);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(60));

        // The first account is being changed. When this returns, the logout waits for its turn. What it does is noted
        // during its turn, so it does not matter how fast this computer is.
        var logout = Host.Accounts.SignOutAsync(new PocketIdLogout(
            Host.Issuer.Issuer, Host.Issuer.Subject, null, "logout-1", Host.Clock.GetUtcNow().AddMinutes(2)));
        Assert.False(logout.IsCompleted);
        gate.Set();
        await Task.WhenAll(all, logout).WaitAsync(TimeSpan.FromSeconds(60));
        var steps = order.ToList();
        var turn = steps.IndexOf(nameof(FakeJellyfin.EndAllSessionsAsync));
        Assert.InRange(turn, 1, 3);
        Assert.InRange(steps.Skip(turn).Count(s => s.StartsWith(nameof(FakeJellyfin.SetPasswordProviderAsync), StringComparison.Ordinal)), 20, int.MaxValue);
    }

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    private void AddPeople()
    {
        foreach (var user in new[]
        {
            Host.Jellyfin.Add("recovery", admin: true), Host.Jellyfin.Add("admin", admin: true), Host.Jellyfin.Add("ordinary"),
            Host.Jellyfin.Add("open", password: false), Host.Jellyfin.Add("directory"), Host.Jellyfin.Add("none"),
        })
        {
            _people.Add(user.Name, user);
        }

        // One of another plugin, and one that Jellyfin has not given any yet.
        Host.Jellyfin.Set(Id("directory"), u => u with { PasswordProviderId = "directory" });
        Host.Jellyfin.Set(Id("none"), u => u with { PasswordProviderId = string.Empty });
        Host.Configure(s => s with { RecoveryAdminId = Id("recovery") });
    }

    private Guid Id(string name) => _people[name].Id;

    private IEnumerable<string> RefusedNames() =>
        Host.Jellyfin.Users.Where(u => u.PasswordProviderId == Refusing).Select(u => u.Name).Order();

    private void AssertOnlyRecoveryIsOpen()
    {
        Assert.Equal(["recovery"], Host.Jellyfin.Users.Where(u => u.PasswordProviderId != Refusing).Select(u => u.Name));
        Assert.Equal(_people["recovery"], Host.Jellyfin.Find(Id("recovery")));
    }

    private Task ChooseRecoveryAsync(Guid id) => Host.Accounts.SaveSettingsAsync(s => s! with { RecoveryAdminId = id });

    private async Task<HttpStatusCode> SignInAsync(object user)
    {
        using var response = user is string name
            ? await Browser.SendAsync(HttpMethod.Post, "/Users/AuthenticateByName", new { Username = name }, null)
            : await Browser.SendAsync(HttpMethod.Post, $"/Users/{user}/Authenticate", null, null);
        return response.StatusCode;
    }

    private async Task<string> PutAsync(string mode, Guid[]? selected = null)
    {
        var (status, body) = await SendAsync("PUT", "passwords", new { mode, selected });
        Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
        Assert.Equal(body, (await SendAsync("GET", "passwords")).Body);
        return body;
    }

    private async Task<List<(string? Kind, Guid User)>> WarningsAsync() =>
        [.. JsonNode.Parse((await SendAsync("GET", "warnings")).Body)!.AsArray().Select(w => (Text(w!["kind"]), w["userId"]!.GetValue<Guid>()))];

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string method, string path, object? body = null)
    {
        using var response = await Browser.SendAsync(new HttpMethod(method), "/PocketId/admin/" + path, body, PluginHost.ApiKey);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
