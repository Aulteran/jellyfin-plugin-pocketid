using System.Buffers;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Runs after Jellyfin was restarted.</summary>
[Trait("Lab", "AfterRestart")]
public class AfterRestartTests(ITestOutputHelper output) : SignInTest(output)
{
    [Fact]
    public async Task Sessions_links_and_the_record_of_the_Pocket_ID_session_survive()
    {
        var before = JsonNode.Parse(await File.ReadAllTextAsync(RestartFile))!;
        var (person, user, token) = (Text(before["person"]), Text(before["user"]), Text(before["token"]));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(token));
        var record = Assert.Single(await SessionsAsync(), s => SubjectOf(s) == person);
        var pocketIdSession = Text(record["PocketIdSessionId"]);
        Assert.NotEmpty(pocketIdSession);
        Assert.Equal(Guid.Parse(user), Guid.Parse(Text(record["UserId"])));

        using var browser = await OpenBrowserAsync(person);
        Assert.Equal(user, (await browser.SignInAsync()).UserId);
        var sessions = (await SessionsAsync()).Where(s => SubjectOf(s) == person).ToList();
        Assert.Equal(2, sessions.Count);
        Assert.NotEqual(Text(sessions[0]["PocketIdSessionId"]), Text(sessions[1]["PocketIdSessionId"]));

        // Unlinking still finds and ends the session from before the restart.
        await AdminAsync(HttpMethod.Delete, $"links/{user}");
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(token));
        Assert.DoesNotContain(await SessionsAsync(), s => SubjectOf(s) == person);
        Evidence("after a restart: old token works, same account at the next sign-in, sid still recorded, unlinking ends the old session");
    }

    [Fact]
    public void The_stored_state_is_private()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Path.GetDirectoryName(StateFile())!;
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
        foreach (var file in Directory.GetFiles(folder))
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
    }

    private static string SubjectOf(JsonNode session) => Text(session["Person"]!["Subject"]);

    private async Task<List<JsonNode>> SessionsAsync() =>
        [.. JsonNode.Parse(await File.ReadAllTextAsync(StateFile()))!["Sessions"]!.AsArray().Select(s => s!)];
}

/// <summary>Runs while Jellyfin is below a base path.</summary>
[Trait("Lab", "BasePath")]
public class BasePathTests(ITestOutputHelper output) : HttpsTest(output)
{
    private const string BasePath = "/lab-base";

    [Fact]
    public async Task Signing_in_works_below_a_base_path()
    {
        Lab.BasePath = BasePath;
        await SetPublicUrlAsync(Lab.JellyfinUrl + BasePath);
        try
        {
            var person = await CreatePersonAsync();
            using var browser = await OpenBrowserAsync(person.Id, publicUrl: Lab.JellyfinUrl + BasePath);
            var (status, page) = await browser.GoAsync("?returnUrl=%2Fweb%2F%23%2Fhome");
            Assert.True(status == HttpStatusCode.OK, page);
            var (_, body) = await browser.CompleteAsync(page);
            Assert.Equal($"{Lab.JellyfinUrl}{BasePath}/web/#/home", Text(body["returnUrl"]));
            var me = await Lab.JellyfinAsync(HttpMethod.Get, "/Users/Me", null, Text(body["accessToken"]));
            Assert.Equal(person.Name, Text(me!["Name"]));
            Evidence($"start, callback and return address are all below {BasePath}");
        }
        finally
        {
            await SetPublicUrlAsync(Lab.JellyfinUrl);
        }
    }

    [Fact]
    public async Task Signing_in_works_over_HTTPS_below_a_base_path()
    {
        Lab.BasePath = BasePath;
        await CheckHttpsAsync(BasePath);
    }
}

/// <summary>Runs just before the plugin is taken away.</summary>
[Trait("Lab", "BeforeStop")]
public class ScimBeforeStopTests(ITestOutputHelper output) : ScimTest(output)
{
    [Fact]
    public async Task Two_closed_accounts_are_left_for_the_time_without_the_plugin()
    {
        var one = await CreatePersonAsync();
        var two = await CreatePersonAsync();
        await SyncTwiceAsync();
        await ChangePersonAsync(one.Id, "disabled", true);
        await ChangePersonAsync(two.Id, "disabled", true);
        await SyncTwiceAsync();
        await File.WriteAllTextAsync(StoppedFile, new JsonObject
        {
            ["one"] = one.Id, ["two"] = two.Id,
            ["oneUser"] = Text((await FindUserAsync(one.Name))!["Id"]), ["twoUser"] = Text((await FindUserAsync(two.Name))!["Id"]),
        }.ToJsonString());
    }
}

/// <summary>Runs while Jellyfin is running without the plugin.</summary>
[Trait("Lab", "Stopped")]
public class ScimStoppedTests(ITestOutputHelper output) : SignInTest(output)
{
    [Fact]
    public async Task An_administrator_changes_accounts_and_the_plugin_does_not_see_it()
    {
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(
            HttpMethod.Get, "/PocketId/admin/status", null, await Lab.JellyfinAdminTokenAsync()));
        var people = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Lab.Data, "run", "scim-stopped.json")))!;
        await SetPolicyAsync(Text(people["oneUser"]), "IsDisabled", false);
        await SetPolicyAsync(Text(people["oneUser"]), "IsDisabled", true);
        await SetPolicyAsync(Text(people["twoUser"]), "EnableAllFolders", false);
    }

    /// <summary>The state file as a crash leaves it just after a link was removed and before any session ended.</summary>
    [Fact]
    public async Task A_link_is_removed_and_the_sessions_are_still_there()
    {
        var user = await CreateJellyfinUserAsync(await Lab.JellyfinAdminTokenAsync(), null);
        var (_, token) = await PasswordAsync(user.Name, user.Password);
        var television = await QuickConnectAsync(token!);
        var file = StateFile();
        var state = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        Assert.Empty(state["Ending"]!.AsArray());
        state["Ending"]!.AsArray().Add(Guid.Parse(user.Id).ToString());
        await File.WriteAllTextAsync(file, state.ToJsonString());
        await File.WriteAllTextAsync(EndingFile, new JsonObject { ["user"] = user.Id, ["app"] = token, ["television"] = television }.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(token!));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(television));
    }
}

/// <summary>Runs when the plugin is back.</summary>
[Trait("Lab", "AfterStop")]
public class ScimAfterStopTests(ITestOutputHelper output) : ScimTest(output, keepLinks: true)
{
    [Fact]
    public async Task What_was_disabled_by_hand_in_the_meantime_stays_disabled()
    {
        var people = JsonNode.Parse(await File.ReadAllTextAsync(StoppedFile))!;
        var (one, two) = (Text(people["one"]), Text(people["two"]));
        await SetMembersAsync(one, two);
        await ChangePersonAsync(one, "disabled", false);
        await ChangePersonAsync(two, "disabled", false);
        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(Text(people["oneUser"])));
        Assert.False(await IsDisabledAsync(Text(people["twoUser"])));
        Assert.False((bool)(await GetUserAsync(Text(people["twoUser"])))["Policy"]!["EnableAllFolders"]!);
        Evidence("plugin not running: enabled and disabled by hand stays disabled; only the libraries changed is enabled again, with the new libraries");
    }

    [Fact]
    public async Task Sessions_that_a_crash_left_after_removing_a_link_have_ended()
    {
        var before = JsonNode.Parse(await File.ReadAllTextAsync(EndingFile))!;
        await WaitForEndAsync(Text(before["app"]));
        await WaitForEndAsync(Text(before["television"]));
        Assert.False(await IsDisabledAsync(Text(before["user"])));
        Assert.Empty(JsonNode.Parse(await File.ReadAllTextAsync(StateFile()))!["Ending"]!.AsArray());
        Evidence("cut off between removing a link and ending the sessions: the start of the plugin ends them, app and TV 401, account still enabled");
    }
}

/// <summary>Leaves refused accounts for a restart and for the time without the plugin.</summary>
[Trait("Lab", "BeforeStop")]
public class PasswordsBeforeStopTests(ITestOutputHelper output) : PasswordTest(output, keepLinks: true)
{
    [Fact]
    public async Task Passwords_stay_refused_when_the_plugin_stops()
    {
        var file = new JsonObject();
        foreach (var name in new[] { "one", "two", "three" })
        {
            var user = await CreateUserAsync();
            await SetPolicyAsync(user.Id, "LoginAttemptsBeforeLockout", 3);
            file[name] = new JsonObject { ["name"] = user.Name, ["password"] = user.Password, ["id"] = user.Id };
        }

        await SetModeAsync("RefuseEveryone");
        await File.WriteAllTextAsync(RefusedFile, file.ToJsonString());
    }
}

/// <summary>Runs after a restart with the plugin.</summary>
[Trait("Lab", "PasswordsRestarted")]
public class PasswordsRestartedTests(ITestOutputHelper output) : PasswordTest(output, keepLinks: true)
{
    [Fact]
    public async Task Passwords_are_still_refused()
    {
        Assert.Equal("RefuseEveryone", Text((await AdminAsync(HttpMethod.Get, "passwords"))!["mode"]));
        foreach (var user in await ReadRefusedAsync())
        {
            Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(user));
        }

        Assert.Equal(HttpStatusCode.OK, await TryAsync(Lab.JellyfinUser("recovery")));
        Evidence("after a restart: refused with 403, recovery administrator OK");
    }
}

/// <summary>Base for tests of passwords while there is no plugin to talk to.</summary>
public abstract class PasswordWithoutPluginTest(ITestOutputHelper output) : PasswordTest(output), IAsyncLifetime
{
    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}

/// <summary>Runs after an administrator disabled the plugin on Jellyfin's page and restarted.</summary>
[Trait("Lab", "Disabled")]
public class PasswordsDisabledTests(ITestOutputHelper output) : PasswordWithoutPluginTest(output)
{
    [Fact]
    public async Task With_the_plugin_disabled_refused_accounts_stay_closed()
    {
        var recovery = Lab.JellyfinUser("recovery");
        Assert.Equal(HttpStatusCode.OK, await TryAsync(recovery));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Get, "/PocketId/start", null, null));

        // Only once: Jellyfin counts it, and the next round needs the account.
        var user = (await ReadRefusedAsync())[2];
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(user.Name, user.Password)).Status);
        Assert.Equal(1, (int)(await GetUserAsync(user.Id))["Policy"]!["InvalidLoginAttemptCount"]!);
        Evidence("plugin disabled on Jellyfin's page: 401 for a refused account, counted; recovery administrator OK");
    }
}

/// <summary>Runs while Jellyfin is running without the plugin. Phase 5 writes the uninstall guide from this.</summary>
[Trait("Lab", "Stopped")]
public class PasswordsStoppedTests(ITestOutputHelper output) : PasswordWithoutPluginTest(output)
{
    [Fact]
    public async Task Without_the_plugin_refused_accounts_stay_closed_until_an_administrator_opens_them()
    {
        var token = await AdminTokenAsync();
        var (one, two, three) = await ReadRefusedAsync() is [var a, var b, var c] ? (a, b, c) : throw new InvalidOperationException();
        Assert.Equal(HttpStatusCode.OK, await TryAsync(Lab.JellyfinUser("recovery")));

        // Three wrong answers in a row, because Jellyfin now counts: the account is locked like any other.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(one.Name, one.Password)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(one.Name, one.Password)).Status);
        Assert.False((bool)(await GetUserAsync(one.Id))["Policy"]!["IsDisabled"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(one.Name, one.Password)).Status);
        Assert.True((bool)(await GetUserAsync(one.Id))["Policy"]!["IsDisabled"]!);

        // A new password alone looks as if it had worked, and has not.
        var changed = Guid.NewGuid().ToString();
        await SetPasswordAsync(two.Id, changed);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(two.Name, changed)).Status);
        Assert.Equal(Refusing, await ProviderAsync(two.Id));

        // With Jellyfin's own provider, the old password is back, and a new one can be set.
        await SetPolicyAsync(two.Id, "AuthenticationProviderId", Jellyfins);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(two.Name, string.Empty)).Status);
        Assert.Equal(HttpStatusCode.OK, await TryAsync(two));
        await SetPasswordAsync(two.Id, changed);
        Assert.Equal(HttpStatusCode.OK, await TryAsync(two with { Password = changed }));
        await SetPasswordAsync(two.Id, two.Password);

        // Quick Connect goes on, for whoever is still signed in somewhere.
        var session = (await PasswordAsync(two.Name, two.Password)).Token!;
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(await QuickConnectAsync(session)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(three.Name, string.Empty)).Status);
        Evidence("without the plugin: 401 for refused accounts, counted as wrong passwords (limit 3: disabled); recovery administrator OK; "
            + "setting a password returns success and does nothing; after choosing Jellyfin's provider the old password works again");
    }
}

/// <summary>Runs when the plugin is back.</summary>
[Trait("Lab", "AfterStop")]
public class PasswordsAfterStopTests(ITestOutputHelper output) : PasswordTest(output, keepLinks: true)
{
    [Fact]
    public async Task The_setting_holds_again_and_can_be_undone()
    {
        var (one, two, three) = await ReadRefusedAsync() is [var a, var b, var c] ? (a, b, c) : throw new InvalidOperationException();
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(two));
        Assert.Equal(Refusing, await ProviderAsync(two.Id));
        await SetModeAsync("Allow");
        Assert.Equal(HttpStatusCode.OK, await TryAsync(two));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(three));

        // Jellyfin locked it while the plugin was gone. Only an administrator undoes that.
        Assert.True((bool)(await GetUserAsync(one.Id))["Policy"]!["IsDisabled"]!);
        await SetPolicyAsync(one.Id, "IsDisabled", false);
        Assert.Equal(HttpStatusCode.OK, await TryAsync(one));
        Assert.DoesNotContain(
            (await AdminAsync(HttpMethod.Get, "warnings"))!.AsArray(), w => Text(w!["kind"]).StartsWith("password", StringComparison.Ordinal));
        Evidence("plugin back: the account opened by hand is refused again; allowed: all passwords as before, the locked account after enabling it");
    }
}

/// <summary>Runs last. Jellyfin logs every request address and everything the plugin says; see lab.py.</summary>
[Trait("Lab", "Logs")]
public partial class LogTests(ITestOutputHelper output) : LabTest(output)
{
    [Fact]
    public void No_secret_code_or_token_is_in_any_Jellyfin_log()
    {
        var data = Lab.Data;
        List<string> files = [Path.Combine(data, "run", "jellyfin.log")];
        files.AddRange(Directory.GetDirectories(data, "jellyfin-*").SelectMany(d => Directory.GetFiles(Path.Combine(d, "log"))));
        var lines = files.SelectMany(ReadLines).ToList();

        // The search would find something: addresses are logged, also the callback's and with queries.
        Assert.Contains(lines, l => l.Contains("/PocketId/callback to ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("/PocketId/start?returnUrl=", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("signed in with Pocket ID", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Pocket ID sign-in refused", StringComparison.Ordinal));

        Assert.Contains(lines, l => l.Contains("/PocketId/scim/v2/Users", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("A new SCIM token was made", StringComparison.Ordinal));

        // None of these stops a test by itself: the repair at start, and failures nobody expected.
        Assert.Contains(lines, l => l.Contains("/PocketId/backchannel-logout to ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("was signed out everywhere, as Pocket ID asked", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("signed out at Pocket ID, which ended", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("The password setting was changed to RefuseEveryone", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("was signed out everywhere, because the link was removed", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Refused: WrongPassword.", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Could not end every session", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("A logout request failed", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Could not make the password", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Could not finish taking access away", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Could not look at accounts", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("A SCIM request failed", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Could not tidy up", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Pocket ID sign-in failed", StringComparison.Ordinal));

        // Jellyfin's own SessionManager writes an access token when it ends a session. Nothing else may.
        var jellyfins = lines.RemoveAll(l => JellyfinLogout().IsMatch(l));
        var secrets = JellyfinBrowser.SecretsSeen(Lab);
        secrets.Add(Lab.ClientSecret);
        Assert.True(secrets.Count > 100, $"Only {secrets.Count} secrets were written down.");
        // All at once: the sign-out rounds leave hundreds of thousands of lines.
        var searched = SearchValues.Create([.. secrets, .. secrets.Select(Uri.EscapeDataString)], StringComparison.OrdinalIgnoreCase);
        var leaks = lines.Where(l => IdToken().IsMatch(l) || l.AsSpan().ContainsAny(searched)).ToList();
        // Not the line itself: this output is not private.
        Assert.True(leaks.Count == 0, $"{leaks.Count} log lines hold a secret.");
        Evidence($"{secrets.Count} secrets searched for in {lines.Count} lines of {files.Count} files: none found; "
            + $"{jellyfins} lines are Jellyfin's own \"Logging out access token\"");
    }

    private static IEnumerable<string> ReadLines(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    [GeneratedRegex(@"Emby\.Server\.Implementations\.Session\.SessionManager: Logging out access token ""?[0-9a-f]{32}""?$")]
    private static partial Regex JellyfinLogout();

    [GeneratedRegex(@"eyJ[\w-]+\.[\w-]+\.")]
    private static partial Regex IdToken();
}
