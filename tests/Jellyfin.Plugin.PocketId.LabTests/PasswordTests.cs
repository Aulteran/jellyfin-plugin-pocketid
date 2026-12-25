using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Base for tests about whose password is refused.</summary>
public abstract class PasswordTest(ITestOutputHelper output, bool keepLinks = false) : ScimTest(output, keepLinks)
{
    protected const string Refusing = "Jellyfin.Plugin.PocketId.Passwords.RefusingAuthenticationProvider";
    protected const string Jellyfins = "Jellyfin.Server.Implementations.Users.DefaultAuthenticationProvider";

    /// <summary>Gets the file that carries refused accounts through the rounds without the plugin.</summary>
    protected string RefusedFile => Path.Combine(Lab.Data, "run", "passwords-refused.json");

    protected async Task<List<(string Name, string Password, string Id)>> ReadRefusedAsync() =>
        [.. JsonNode.Parse(await File.ReadAllTextAsync(RefusedFile))!.AsObject()
            .Select(u => (Text(u.Value!["name"]), Text(u.Value["password"]), Text(u.Value["id"])))];

    /// <summary>Changes the setting and requires that every account fits it afterwards.</summary>
    protected async Task SetModeAsync(string mode, params string[] selected)
    {
        var answer = await AdminAsync(HttpMethod.Put, "passwords", new { mode, selected });
        Assert.Equal(mode, Text(answer!["mode"]));
        Assert.Empty(answer["pending"]!.AsArray());
    }

    /// <summary>Signs in as the recovery administrator on a device of its own, so that the token lasts.</summary>
    protected async Task<string> AdminTokenAsync()
    {
        var recovery = Lab.JellyfinUser("recovery");
        return (await PasswordAsync(recovery.Name, recovery.Password)).Token!;
    }

    protected async Task<string> ProviderAsync(string userId) =>
        Text((await GetUserAsync(userId))["Policy"]!["AuthenticationProviderId"]);

    protected async Task SetPasswordAsync(string userId, string password) => await Lab.JellyfinAsync(
        HttpMethod.Post, $"/Users/Password?userId={userId}", new { NewPw = password }, await AdminTokenAsync());

    /// <summary>Creates a user of Jellyfin's own, with a session that shows whether Quick Connect works.</summary>
    protected async Task<(string Name, string Password, string Id)> CreateUserAsync(string? provider = null) =>
        await CreateJellyfinUserAsync(await AdminTokenAsync(), provider);

    /// <summary>Tries a password in every way Jellyfin 12 has, and requires the same answer each time.</summary>
    protected async Task<HttpStatusCode> TryAsync((string Name, string Password, string Id) user)
    {
        var web = (await PasswordAsync(user.Name, user.Password, "Jellyfin Web")).Status;
        var app = (await PasswordAsync(user.Name.ToUpperInvariant(), user.Password)).Status;
        var old = await StatusAsync(
            HttpMethod.Post, $"/Users/{user.Id}/Authenticate?pw={Uri.EscapeDataString(user.Password)}", null, null);
        Assert.Equal(web, app);
        // The older address wants a password that is not empty, whoever it is for.
        Assert.Equal(user.Password.Length == 0 ? HttpStatusCode.BadRequest : web, old);
        return web;
    }
}

/// <summary>Refusing passwords on the real Jellyfin.</summary>
[Trait("Lab", "Passwords")]
public class PasswordTests(ITestOutputHelper output) : PasswordTest(output), IAsyncLifetime
{
    async Task IAsyncLifetime.DisposeAsync()
    {
        await SetModeAsync("Allow");
        await DisposeAsync();
    }

    [Fact]
    public async Task What_an_administrator_changes_at_the_same_moment_is_kept()
    {
        var token = await AdminTokenAsync();
        var user = await CreateUserAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var saves = 0;
        var plugin = Task.Run(async () =>
        {
            for (; !stop.IsCancellationRequested; saves += 2)
            {
                await SetModeAsync("RefuseSelected", user.Id);
                await SetModeAsync("Allow");
            }
        });

        var (changes, retries, lost) = (0, 0, 0);
        var expected = false;
        while (!plugin.IsCompleted)
        {
            var policy = (await Lab.JellyfinAsync(HttpMethod.Get, $"/Users/{user.Id}", null, token))!["Policy"]!.DeepClone();
            lost += (bool)policy["IsDisabled"]! == expected && (bool)policy["EnableContentDownloading"]! != expected ? 0 : 1;
            expected = !expected;
            policy["IsDisabled"] = expected;
            policy["EnableContentDownloading"] = !expected;

            // Jellyfin refuses to save a user who changed since it read them, and the administrator tries again.
            while (await StatusAsync(HttpMethod.Post, $"/Users/{user.Id}/Policy", policy, token) != HttpStatusCode.OK)
            {
                Assert.True(++retries < 1000, "The administrator cannot save the user.");
            }

            changes++;
        }

        await plugin;
        Assert.True(changes > 10 && saves > 10, $"Only {changes} changes and {saves} saves.");
        Assert.Equal(0, lost);
        await DeleteJellyfinUserAsync(token, user.Id);
        Evidence($"{changes} changes of an administrator ({retries} tried again) while the plugin saved the same user {saves} times: none lost");
    }

    [Fact]
    public async Task Every_mode_refuses_the_right_people_everywhere_and_is_undone_exactly()
    {
        var token = await AdminTokenAsync();
        var (recovery, admin, viewer) = (Lab.JellyfinUser("recovery"), Lab.JellyfinUser("admin"), Lab.JellyfinUser("viewer"));
        var open = await CreateUserAsync();
        await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/Password?userId={open.Id}", new { ResetPassword = true }, token);
        open.Password = string.Empty;
        var other = await CreateUserAsync("Example.Another.Provider");
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        await browser.SignInAsync();
        var before = await SnapshotAsync();
        Assert.Equal(HttpStatusCode.OK, await TryAsync(open));

        List<string> evidence = [];
        foreach (var (mode, refused) in new[]
        {
            ("Allow", Array.Empty<string>()), ("RefuseSelected", [viewer.Id, open.Id]), ("RefuseEveryone", [admin.Id, viewer.Id, open.Id]),
        })
        {
            await SetModeAsync(mode, mode == "RefuseSelected" ? refused : []);
            foreach (var user in new[] { recovery, admin, viewer, open })
            {
                var expected = refused.Contains(user.Id) ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
                Assert.Equal(expected, await TryAsync(user));
                Assert.Equal(expected == HttpStatusCode.OK ? Jellyfins : Refusing, await ProviderAsync(user.Id));
            }

            Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync("nobody-with-this-name", "x")).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(recovery.Name, "wrong")).Status);

            // The person with Pocket ID confirms their TV. A password plays no part in either.
            var (_, web) = await browser.SignInAsync();
            Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(await QuickConnectAsync(web)));
            evidence.Add($"{mode}: recovery administrator OK, {refused.Length} of 3 others refused, Quick Connect and Pocket ID work");
        }

        await SetModeAsync("Allow");
        Assert.Equal(before, await SnapshotAsync());
        foreach (var user in new[] { recovery, admin, viewer, open })
        {
            Assert.Equal(HttpStatusCode.OK, await TryAsync(user));
        }

        Assert.NotEqual(HttpStatusCode.OK, (await PasswordAsync(viewer.Name, string.Empty)).Status);
        Assert.Equal("Example.Another.Provider", await ProviderAsync(other.Id));
        await DeleteJellyfinUserAsync(token, open.Id);
        await DeleteJellyfinUserAsync(token, other.Id);
        Evidence(string.Join("; ", evidence) + ". By name, as the web client, and at the older /Users/{id}/Authenticate. Undone: every policy as before");

        // Everything about each user that Jellyfin shows, but for when they were last seen.
        async Task<string> SnapshotAsync()
        {
            var users = (await Lab.JellyfinAsync(HttpMethod.Get, "/Users", null, await AdminTokenAsync()))!.AsArray();
            foreach (var user in users)
            {
                user!.AsObject().Remove("LastLoginDate");
                user.AsObject().Remove("LastActivityDate");
                foreach (var schedule in user["Policy"]!["AccessSchedules"]!.AsArray())
                {
                    // The number of a database row. Jellyfin writes the same schedules anew whenever it saves a user.
                    schedule!.AsObject().Remove("Id");
                }
            }

            return users.ToJsonString();
        }
    }

    [Theory]
    [InlineData("/emby/Users/AuthenticateByName")]
    [InlineData("/mediabrowser/Users/AuthenticateByName")]
    public async Task There_is_no_other_way_to_use_a_password(string path)
    {
        // Older servers had these. If one came back, the test above would have to try it too.
        var viewer = Lab.JellyfinUser("viewer");
        var status = await StatusAsync(HttpMethod.Post, path, new { Username = viewer.Name, Pw = viewer.Password }, null);
        Assert.Contains(status, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Evidence($"{path}: {(int)status}");
    }

    [Fact]
    public async Task Changing_and_resetting_a_password_never_opens_an_account()
    {
        var token = await AdminTokenAsync();
        var user = await CreateUserAsync();
        var session = (await PasswordAsync(user.Name, user.Password)).Token!;
        await SetModeAsync("RefuseEveryone");

        var reset = await StatusAsync(HttpMethod.Post, $"/Users/Password?userId={user.Id}", new { ResetPassword = true }, token);
        Assert.Equal(HttpStatusCode.BadRequest, reset);
        var own = await StatusAsync(HttpMethod.Post, "/Users/Password", new { CurrentPw = user.Password, NewPw = "new" }, session);
        Assert.Equal(HttpStatusCode.Forbidden, own);
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(user));

        // An administrator may set one. It works from the moment passwords are allowed again.
        var changed = user with { Password = Guid.NewGuid().ToString() };
        await SetPasswordAsync(user.Id, changed.Password);
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(changed));

        // The PIN from a file on the server becomes the password, as always. It too has to wait.
        var forgot = await Lab.JellyfinAsync(HttpMethod.Post, "/Users/ForgotPassword", new { EnteredUsername = user.Name });
        var pin = Text(JsonNode.Parse(await File.ReadAllTextAsync(Text(forgot!["PinFile"])))!["Pin"]);
        Assert.True((bool)(await Lab.JellyfinAsync(HttpMethod.Post, "/Users/ForgotPassword/Pin", new { Pin = pin }))!["Success"]!);
        var pinned = user with { Password = pin };
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(pinned));
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(user with { Password = string.Empty }));

        await SetModeAsync("Allow");
        Assert.NotEqual(HttpStatusCode.OK, await TryAsync(user with { Password = string.Empty }));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(pinned));
        await DeleteJellyfinUserAsync(token, user.Id);
        Evidence("while refused: reset 400, own change 403, change by an administrator and by PIN stored but not usable; allowed again: the last one works, an empty one does not");
    }

    [Fact]
    public async Task Accounts_made_by_hand_while_passwords_are_refused_are_refused_too()
    {
        var token = await AdminTokenAsync();
        await SetModeAsync("RefuseEveryone");
        var user = await CreateUserAsync();
        var name = NewName("lab-open");
        var open = (Name: name, Password: string.Empty,
            Id: Text((await Lab.JellyfinAsync(HttpMethod.Post, "/Users/New", new { Name = name }, token))!["Id"]));
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(user));
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(open));

        // An administrator who chooses Jellyfin's provider on the user's page does not get around the setting.
        await SetPolicyAsync(user.Id, "AuthenticationProviderId", Jellyfins);
        Assert.Equal(Refusing, await ProviderAsync(user.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(user));

        await SetModeAsync("Allow");
        Assert.Equal(HttpStatusCode.OK, await TryAsync(user));
        Assert.NotEqual(HttpStatusCode.OK, await TryAsync(open));
        await DeleteJellyfinUserAsync(token, user.Id);
        await DeleteJellyfinUserAsync(token, open.Id);
        Evidence("made by hand with and without a password: both 403; allowed again: the password works, and the one without did not become open");
    }

    [Fact]
    public async Task The_recovery_administrator_cannot_be_lost_while_passwords_are_refused()
    {
        var token = await AdminTokenAsync();
        var recovery = Lab.JellyfinUser("recovery");
        await SetModeAsync("RefuseSelected");
        var policy = (await GetUserAsync(recovery.Id))["Policy"]!;
        foreach (var (name, value) in new (string, JsonNode)[]
        {
            ("IsAdministrator", false), ("IsDisabled", true), ("AuthenticationProviderId", Refusing),
        })
        {
            var changed = policy.DeepClone();
            changed[name] = value;
            Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(HttpMethod.Post, $"/Users/{recovery.Id}/Policy", changed, token));
        }

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(HttpMethod.Delete, $"/Users/{recovery.Id}", null, token));
        var reset = await StatusAsync(HttpMethod.Post, $"/Users/Password?userId={recovery.Id}", new { ResetPassword = true }, token);
        Assert.Equal(HttpStatusCode.BadRequest, reset);
        Assert.Equal(HttpStatusCode.OK, await TryAsync(recovery));
        Assert.Equal(policy.ToJsonString(), (await GetUserAsync(recovery.Id))["Policy"]!.ToJsonString());
        Evidence("demote, disable, change the provider, delete: 409 from the plugin; remove the password: 400 from Jellyfin");
    }

    [Fact]
    public async Task What_can_shut_the_recovery_administrator_out_is_warned_about()
    {
        // One session for everything: at closed hours there is no new one.
        var token = await AdminTokenAsync();
        var id = Lab.JellyfinUser("recovery").Id;
        var before = (await GetUserAsync(id))["Policy"]!.DeepClone();
        Assert.Empty(await WarningsAsync());
        try
        {
            await SetAsync("LoginAttemptsBeforeLockout", 5);
            await SetAsync("EnableRemoteAccess", false);
            // Jellyfin compares with local time. This hour is always far from now.
            var hour = DateTime.Now.Hour < 12 ? 20 : 4;
            await SetAsync("AccessSchedules", Schedule(hour, hour + 1));
            Assert.Equal(["recoveryAdministratorLockout 5", "recoveryAdministratorNoRemoteAccess ", "recoveryAdministratorClosedNow "], await WarningsAsync());
            await SetAsync("AccessSchedules", Schedule(0, 24));
            Assert.Contains("recoveryAdministratorSchedule ", await WarningsAsync());

            // It is not refused.
            await SetModeAsync("RefuseEveryone");
            await SetModeAsync("Allow");
        }
        finally
        {
            await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/{id}/Policy", before, token);
        }

        Assert.Empty(await WarningsAsync());
        Evidence("recovery administrator with a limit of 5, no remote access and closed hours: three warnings, passwords can still be refused; none after it was undone");

        async Task SetAsync(string name, JsonNode value)
        {
            var policy = (await Lab.JellyfinAsync(HttpMethod.Get, "/Users/" + id, null, token))!["Policy"]!.DeepClone();
            policy[name] = value;
            await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/{id}/Policy", policy, token);
        }

        async Task<List<string>> WarningsAsync() => [.. (await Lab.JellyfinAsync(HttpMethod.Get, "/PocketId/admin/warnings", null, token))!.AsArray()
            .Where(w => Text(w!["kind"]).StartsWith("recovery", StringComparison.Ordinal))
            .Select(w => $"{Text(w!["kind"])} {w["detail"]?.GetValue<string>()}")];

        static JsonArray Schedule(int start, int end) =>
            [new JsonObject { ["DayOfWeek"] = "Everyday", ["StartHour"] = start, ["EndHour"] = end }];
    }

    [Fact]
    public async Task Refused_passwords_lock_nobody_out_and_allowed_ones_still_do()
    {
        var token = await AdminTokenAsync();
        var (control, user) = (await CreateUserAsync(), await CreateUserAsync());
        await SetPolicyAsync(control.Id, "LoginAttemptsBeforeLockout", 3);
        await SetPolicyAsync(user.Id, "LoginAttemptsBeforeLockout", 3);
        await SetModeAsync("RefuseSelected", user.Id);

        // Old apps keep sending the password they once saved, and some of them an old one.
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await PasswordAsync(user.Name, i % 2 == 0 ? user.Password : "wrong")).Status);
        }

        Assert.Equal((false, 0), await LockAsync(user.Id));
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal((false, i - 1), await LockAsync(control.Id));
            Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(control.Name, "wrong")).Status);
        }

        Assert.True((await LockAsync(control.Id)).IsDisabled);
        Assert.Equal(HttpStatusCode.Forbidden, (await PasswordAsync(control.Name, control.Password)).Status);

        // Allowed again: nothing has been counted, and the protection is what it was.
        await SetModeAsync("Allow");
        await PasswordAsync(user.Name, "wrong");
        Assert.Equal((false, 1), await LockAsync(user.Id));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(user));
        for (var i = 0; i < 3; i++)
        {
            await PasswordAsync(user.Name, "wrong");
        }

        Assert.True((await LockAsync(user.Id)).IsDisabled);
        await DeleteJellyfinUserAsync(token, control.Id);
        await DeleteJellyfinUserAsync(token, user.Id);
        Evidence("limit 3: ten refused passwords count as 0 and disable nobody; three wrong ones at an account whose password is allowed disable it, before and after");
    }

    [Fact]
    public async Task An_account_that_Jellyfin_locked_stays_locked_like_one_disabled_by_hand()
    {
        var person = await CreatePersonAsync();
        await SyncTwiceAsync();
        var id = Text((await FindUserAsync(person.Name))!["Id"]);
        await SetPolicyAsync(id, "LoginAttemptsBeforeLockout", 3);
        for (var i = 0; i < 3; i++)
        {
            await PasswordAsync(person.Name, "wrong");
        }

        Assert.True((await LockAsync(id)).IsDisabled);
        await SetModeAsync("RefuseEveryone");
        await SyncTwiceAsync();
        await SetGroupAsync(person.Id, member: false);
        await SyncTwiceAsync();
        await SetGroupAsync(person.Id, member: true);
        await SyncTwiceAsync();
        Assert.True((await LockAsync(id)).IsDisabled);
        Assert.False((bool)(await LinkOfAsync(id))["disabledByPlugin"]!);

        // An administrator undoes it. From then on refused passwords cannot do it again.
        await SetPolicyAsync(id, "IsDisabled", false);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await PasswordAsync(person.Name, "wrong")).Status);
        }

        Assert.False((await LockAsync(id)).IsDisabled);

        // Refusing and allowing does not count as somebody's change: what the plugin disables, it enables.
        await SetGroupAsync(person.Id, member: false);
        await SyncTwiceAsync();
        Assert.True((await LockAsync(id)).IsDisabled);
        await SetModeAsync("Allow");
        await SetModeAsync("RefuseEveryone");
        await SetGroupAsync(person.Id, member: true);
        await SyncTwiceAsync();
        Assert.False((await LockAsync(id)).IsDisabled);
        Evidence("locked by Jellyfin: stays disabled through syncs, removal and return, until an administrator enables it; disabled by the plugin: enabled again in spite of two changes of the setting");
    }

    [Fact]
    public async Task What_a_password_does_for_an_administrator_who_lost_access()
    {
        // A sentence in README.md, checked in each mode.
        var token = await AdminTokenAsync();
        List<string> evidence = [];
        foreach (var (mode, isSelected, isOpen) in new[]
        {
            ("Allow", false, true), ("RefuseSelected", false, true), ("RefuseSelected", true, false), ("RefuseEveryone", false, false),
        })
        {
            var person = await CreatePersonAsync();
            var user = await CreateUserAsync();
            await SetPolicyAsync(user.Id, "IsAdministrator", true);
            await AdminAsync(HttpMethod.Put, $"links/{user.Id}", new { subject = person.Id });
            await SetModeAsync(mode, isSelected ? [user.Id] : []);
            using var browser = await OpenBrowserAsync(person.Id);
            var (_, web) = await browser.SignInAsync();
            await SyncTwiceAsync();
            await SetGroupAsync(person.Id, member: false);
            await SyncTwiceAsync();
            await WaitForEndAsync(web);
            Assert.Contains((await AdminAsync(HttpMethod.Get, "warnings"))!.AsArray(), w =>
                Text(w!["kind"]) == "administratorWithoutAccess" && Guid.Parse(Text(w["userId"])) == Guid.Parse(user.Id));
            Assert.False(await IsDisabledAsync(user.Id));
            Assert.Equal(isOpen ? HttpStatusCode.OK : HttpStatusCode.Forbidden, await TryAsync(user));
            evidence.Add($"{mode}{(mode == "RefuseSelected" ? isSelected ? ", selected" : ", not selected" : string.Empty)}: "
                + (isOpen ? "password works" : "password refused"));
            await AdminAsync(HttpMethod.Delete, $"links/{user.Id}");
            await DeleteJellyfinUserAsync(token, user.Id);
        }

        Evidence("linked administrator without access, signed out and still enabled: " + string.Join("; ", evidence));
    }

    /// <summary>Gets what Jellyfin knows about wrong passwords. Its count is of failures in a row.</summary>
    private async Task<(bool IsDisabled, int Failures)> LockAsync(string userId)
    {
        var policy = (await GetUserAsync(userId))["Policy"]!;
        return ((bool)policy["IsDisabled"]!, (int)policy["InvalidLoginAttemptCount"]!);
    }
}
