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

    private string StateFile() => Assert.Single(Directory.GetFiles(
        Lab.Data, "state.json", new EnumerationOptions { RecurseSubdirectories = true }));

    private async Task<List<JsonNode>> SessionsAsync() =>
        [.. JsonNode.Parse(await File.ReadAllTextAsync(StateFile()))!["Sessions"]!.AsArray().Select(s => s!)];
}

/// <summary>Runs while Jellyfin is below a base path.</summary>
[Trait("Lab", "BasePath")]
public class BasePathTests(ITestOutputHelper output) : SignInTest(output)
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
            using var browser = await OpenBrowserAsync(person.Id, basePath: BasePath);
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

    // Leaves the client secret out, so this also shows that the stored one is kept.
    private async Task SetPublicUrlAsync(string url)
    {
        var settings = (await AdminAsync(HttpMethod.Get, "settings"))!.DeepClone().AsObject();
        settings.Remove("hasClientSecret");
        settings["publicUrl"] = url;
        await AdminAsync(HttpMethod.Put, "settings", settings);
    }
}

/// <summary>Runs just before the plugin is taken away.</summary>
[Trait("Lab", "ScimBeforeStop")]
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
[Trait("Lab", "ScimStopped")]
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
}

/// <summary>Runs when the plugin is back.</summary>
[Trait("Lab", "ScimAfterStop")]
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
        var leaks = lines.Where(l => IdToken().IsMatch(l) || secrets.Any(s => l.Contains(s, StringComparison.OrdinalIgnoreCase)
            || l.Contains(Uri.EscapeDataString(s), StringComparison.OrdinalIgnoreCase))).ToList();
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
