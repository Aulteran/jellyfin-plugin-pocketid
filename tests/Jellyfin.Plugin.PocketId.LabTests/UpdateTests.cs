using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>
/// Base for the tests around an update of the plugin or of Jellyfin. The round before leaves people with everything that
/// an update could spoil, and writes down how it all was. The round after looks whether it is the same, and uses it.
/// </summary>
public abstract class UpdateTest(ITestOutputHelper output) : PasswordWithoutPluginTest(output)
{
    // Times that change by using Jellyfin.
    private static readonly string[] Moving = ["LastLoginDate", "LastActivityDate"];

    protected string UpdateFile => Path.Combine(Lab.Data, "run", "update.json");

    protected async Task<JsonNode> ReadAsync() => JsonNode.Parse(await File.ReadAllTextAsync(UpdateFile))!;

    /// <summary>Clicks "Sync now" for the connection that was made before the update.</summary>
    protected Task SyncNowAsync(string provider) =>
        Lab.PocketIdAsync(HttpMethod.Post, $"/admin/scim/service-provider/{provider}/sync");

    /// <summary>Everything about people and settings that an update must leave alone.</summary>
    protected async Task<JsonObject> SnapshotAsync(string viewer)
    {
        var token = await AdminTokenAsync();
        var (users, pictures) = (new JsonObject(), new JsonObject());
        foreach (var user in (await GetAsync("/Users"))!.AsArray())
        {
            var id = Text(user!["Id"]);
            users[id] = Still(user);
            if (user["PrimaryImageTag"] is not null)
            {
                // The tag is only in the database. The file itself is in another folder.
                pictures[id] = Convert.ToHexString(SHA256.HashData(await Lab.Http.GetByteArrayAsync($"{Lab.JellyfinUrl}/UserImage?userId={id}")));
            }
        }

        var history = new JsonObject();
        foreach (var item in (await GetAsync($"/Items?userId={viewer}&recursive=true&includeItemTypes=Movie,Episode"))!["Items"]!.AsArray())
        {
            history[Text(item!["Id"])] = new JsonObject { ["Name"] = Text(item["Name"]), ["UserData"] = item["UserData"]!.DeepClone() };
        }

        return new JsonObject
        {
            ["users"] = users,
            ["pictures"] = pictures,
            ["history"] = history,
            ["settings"] = await GetAsync("/PocketId/admin/settings"),
            ["links"] = Still((await GetAsync("/PocketId/admin/links"))!),
            ["passwords"] = await GetAsync("/PocketId/admin/passwords"),
            ["warnings"] = await GetAsync("/PocketId/admin/warnings"),
            ["loginPage"] = await GetAsync("/Branding/Configuration"),
        };

        async Task<JsonNode?> GetAsync(string path) => (await Lab.JellyfinAsync(HttpMethod.Get, path, null, token))?.DeepClone();
    }

    /// <summary>Requires that everything from before is there and the same. A newer version may add something.</summary>
    protected static void AssertSame(JsonNode before, JsonNode after)
    {
        List<string> differences = [];
        Compare("$", before, after);
        Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences));

        void Compare(string path, JsonNode? old, JsonNode? now)
        {
            if (old is JsonObject members && now is JsonObject found)
            {
                foreach (var (name, value) in members)
                {
                    Compare($"{path}.{name}", value, found[name]);
                }
            }
            else if (old is JsonArray { Count: > 0 } list && now is JsonArray other && list.Count == other.Count)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    Compare($"{path}[{i}]", list[i], other[i]);
                }
            }
            else if (!JsonNode.DeepEquals(old, now))
            {
                differences.Add($"{path}: {old?.ToJsonString() ?? "nothing"} became {now?.ToJsonString() ?? "nothing"}");
            }
        }
    }

    /// <summary>Whether somebody has a TV and a browser from before the update that still work.</summary>
    protected async Task AssertSessionsAsync(JsonNode file)
    {
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(Text(file["browser"])));
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(Text(file["tv"])));
    }

    /// <summary>What the recovery administrator, a refused account and an open one can do in the mode RefuseSelected.</summary>
    protected async Task AssertPasswordsAsync(JsonNode file)
    {
        Assert.Equal(HttpStatusCode.OK, await TryAsync(Lab.JellyfinUser("recovery")));
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(Refused(file)));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(Lab.JellyfinUser("viewer")));
    }

    protected static (string Name, string Password, string Id) Refused(JsonNode file) =>
        (Text(file["refused"]!["name"]), Text(file["refused"]!["password"]), Text(file["refused"]!["id"]));

    private static JsonNode Still(JsonNode node)
    {
        var copy = node.DeepClone();
        foreach (var item in copy is JsonArray list ? list.ToList() : [copy])
        {
            foreach (var name in Moving)
            {
                (item as JsonObject)?.Remove(name);
            }
        }

        return copy;
    }
}

/// <summary>Leaves people with everything that an update could spoil.</summary>
[Trait("Lab", "BeforeUpdate")]
public class BeforeUpdateTests(ITestOutputHelper output) : UpdateTest(output)
{
    [Fact]
    public async Task Everything_that_an_update_could_spoil_is_there()
    {
        // Somebody who had a Jellyfin account and was linked by an administrator.
        var linked = await CreatePersonAsync();
        var existing = await CreateUserAsync();
        await AdminAsync(HttpMethod.Put, $"links/{existing.Id}", new { subject = linked.Id });

        var token = Text((await AdminAsync(HttpMethod.Post, "scim/token"))!["token"]);
        var provider = Text((await Lab.PocketIdAsync(HttpMethod.Post, "/admin/scim/service-provider", new
        {
            endpoint = $"{Lab.JellyfinUrl}/PocketId/scim/v2", token, clientId = Lab.ClientId, skipGroups = false,
        }))!["id"]);
        var (member, closed, byHand) = (await CreatePersonAsync(), await CreatePersonAsync(), await CreatePersonAsync());
        await SyncNowAsync(provider);
        var (memberUser, closedUser, byHandUser) = (await UserIdAsync(member), await UserIdAsync(closed), await UserIdAsync(byHand));

        // Lost access, so the plugin closed the account. Another one was closed by an administrator.
        await SetGroupAsync(closed.Id, member: false);
        await SyncNowAsync(provider);
        Assert.True(await IsDisabledAsync(closedUser));
        await SetPolicyAsync(byHandUser, "IsDisabled", true);

        // A library limit made by hand, a picture set by hand, things watched, and two devices that are signed in.
        var films = Text((await Lab.JellyfinAsync(HttpMethod.Get, "/Library/VirtualFolders", null, await Lab.JellyfinAdminTokenAsync()))!
            .AsArray().First(f => (string?)f!["CollectionType"] == "movies")!["ItemId"]);
        await SetPolicyAsync(memberUser, "EnabledFolders", new JsonArray(films));
        await SetPolicyAsync(memberUser, "EnableAllFolders", false);
        using var browser = await OpenBrowserAsync(member.Id);
        var (userId, session) = await browser.SignInAsync();
        Assert.Equal(memberUser, userId);
        var television = await QuickConnectAsync(session);
        await UploadPictureAsync(userId, Green, session);
        var items = (await Lab.JellyfinAsync(
            HttpMethod.Get, $"/Items?userId={userId}&recursive=true&includeItemTypes=Movie,Episode", null, session))!["Items"]!.AsArray();
        Assert.Equal(2, items.Count);
        await Lab.JellyfinAsync(HttpMethod.Post, $"/UserPlayedItems/{Text(items[0]!["Id"])}?userId={userId}", null, session);
        await Lab.JellyfinAsync(HttpMethod.Post, $"/UserFavoriteItems/{Text(items[0]!["Id"])}?userId={userId}", null, session);
        await Lab.JellyfinAsync(
            HttpMethod.Post, $"/UserItems/{Text(items[1]!["Id"])}/UserData?userId={userId}", new { PlaybackPositionTicks = 20_000_000 }, session);

        await AdminAsync(HttpMethod.Post, "login-button");
        var refused = await CreateUserAsync();
        await SetModeAsync("RefuseSelected", refused.Id);

        // Pocket ID sends nothing more, so all is quiet. The plugin's own picture copies are done by then too.
        await SyncNowAsync(provider);
        await Task.Delay(TimeSpan.FromSeconds(4));
        var file = new JsonObject
        {
            ["provider"] = provider,
            ["browser"] = session,
            ["tv"] = television,
            ["member"] = Person(member, memberUser),
            ["linked"] = Person(linked, existing.Id),
            ["closed"] = Person(closed, closedUser),
            ["byHand"] = Person(byHand, byHandUser),
            ["refused"] = new JsonObject { ["name"] = refused.Name, ["password"] = refused.Password, ["id"] = refused.Id },
        };
        await AssertSessionsAsync(file);
        await AssertPasswordsAsync(file);
        file["before"] = await SnapshotAsync(memberUser);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(Green))), Text(file["before"]!["pictures"]![memberUser]));
        await File.WriteAllTextAsync(UpdateFile, file.ToJsonString());
        Evidence($"left behind with Jellyfin {await VersionAsync()}: {file["before"]!["users"]!.AsObject().Count} users, 4 links, one library limit, "
            + "a film watched and one half watched, a picture set by hand, an account closed by the plugin and one by hand, a refused password, two sessions");
    }

    private static JsonObject Person((string Id, string Name) person, string userId) =>
        new() { ["subject"] = person.Id, ["name"] = person.Name, ["user"] = userId };

    private async Task<string> UserIdAsync((string Id, string Name) person) => Text((await FindUserAsync(person.Name))!["Id"]);

    private async Task<string> VersionAsync() =>
        Text((await Lab.JellyfinAsync(HttpMethod.Get, "/System/Info/Public"))!["Version"]);
}

/// <summary>Looks whether everything is as it was, and then uses it.</summary>
[Trait("Lab", "AfterUpdate")]
public class AfterUpdateTests(ITestOutputHelper output) : UpdateTest(output)
{
    [Fact]
    public async Task Everything_is_as_it_was_and_works()
    {
        var file = await ReadAsync();
        var (member, linked, closed, byHand) = (file["member"]!, file["linked"]!, file["closed"]!, file["byHand"]!);
        var (user, provider) = (Text(member["user"]), Text(file["provider"]));
        AssertSame(file["before"]!, await SnapshotAsync(user));
        await AssertSessionsAsync(file);
        await AssertPasswordsAsync(file);
        var version = Text((await Lab.JellyfinAsync(HttpMethod.Get, "/System/Info/Public"))!["Version"]);
        Evidence($"Jellyfin {version}: users with limits, pictures and closed accounts, history, links, settings, passwords, warnings and the login button "
            + "are the same; the browser and the TV from before are still signed in");

        // Signing in.
        using var browser = await OpenBrowserAsync(Text(member["subject"]));
        var (id, session) = await browser.SignInAsync();
        Assert.Equal(user, id);
        using (var other = await OpenBrowserAsync(Text(linked["subject"])))
        {
            Assert.Equal(Text(linked["user"]), (await other.SignInAsync()).UserId);
        }

        Evidence("sign-in: the same accounts, by SCIM and linked by hand");

        await PlayAsync(user, session);
        await ScanAsync();

        // SCIM: nothing to change, somebody new, and somebody who comes back.
        await SyncNowAsync(provider);
        AssertSame(file["before"]!["users"]!, (await SnapshotAsync(user))["users"]!);
        var person = await CreatePersonAsync();
        await SetGroupAsync(Text(closed["subject"]), member: true);
        await SyncNowAsync(provider);
        Assert.NotNull(await FindUserAsync(person.Name));
        Assert.False(await IsDisabledAsync(Text(closed["user"])));
        Assert.True(await IsDisabledAsync(Text(byHand["user"])));
        Evidence("SCIM with the token from before: no change for anybody, a new account, the closed one open again, the one closed by hand still closed");

        // Signing out: only this browser, and then everywhere.
        await browser.PocketId.SignOutAsync();
        await WaitForEndAsync(session);
        await AssertSessionsAsync(file);
        await SetGroupAsync(Text(member["subject"]), member: false);
        await WaitForEndAsync(Text(file["browser"]));
        await WaitForEndAsync(Text(file["tv"]));
        await SyncNowAsync(provider);
        Assert.True(await IsDisabledAsync(user));
        await SetGroupAsync(Text(member["subject"]), member: true);
        await SyncNowAsync(provider);
        Assert.False(await IsDisabledAsync(user));
        var after = await SnapshotAsync(user);
        AssertSame(file["before"]!["users"]![user]!, after["users"]![user]!);
        AssertSame(file["before"]!["pictures"]![user]!, after["pictures"]![user]!);
        Evidence("sign-out: one browser alone, then everywhere after losing access; back with the same limit and picture");

        await SetModeAsync("RefuseEveryone");
        Assert.Equal(HttpStatusCode.Forbidden, await TryAsync(Lab.JellyfinUser("viewer")));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(Lab.JellyfinUser("recovery")));
        await SetModeAsync("Allow");
        Assert.Equal(HttpStatusCode.OK, await TryAsync(Lab.JellyfinUser("viewer")));
        Assert.Equal(HttpStatusCode.OK, await TryAsync(Refused(file)));
        Evidence("passwords: refused for everybody but the recovery administrator, and all as before when allowed again");
    }

    /// <summary>Plays a film as the file it is, and converted, which needs ffmpeg.</summary>
    private async Task PlayAsync(string userId, string token)
    {
        var film = Text((await Lab.JellyfinAsync(
            HttpMethod.Get, $"/Items?userId={userId}&recursive=true&includeItemTypes=Movie", null, token))!["Items"]![0]!["Id"]);
        var direct = await GetBytesAsync($"/Videos/{film}/stream?static=true");
        Assert.True(direct.Length > 10_000, $"Only {direct.Length} bytes.");

        var info = await Lab.JellyfinAsync(HttpMethod.Post, $"/Items/{film}/PlaybackInfo?userId={userId}", new
        {
            EnableDirectPlay = false,
            EnableDirectStream = false,
            DeviceProfile = new
            {
                TranscodingProfiles = new[] { new { Container = "ts", Type = "Video", VideoCodec = "h264", AudioCodec = "aac", Protocol = "hls", Context = "Streaming" } },
            },
        }, token);
        var playlist = Text(info!["MediaSources"]![0]!["TranscodingUrl"]);
        for (var depth = 0; playlist.Contains(".m3u8", StringComparison.Ordinal); depth++)
        {
            Assert.True(depth < 3, "Playlists lead only to playlists.");
            var lines = System.Text.Encoding.UTF8.GetString(await GetBytesAsync(playlist)).Split('\n');
            var next = lines.First(l => l.Length > 0 && l[0] != '#').Trim();
            playlist = new Uri(new Uri(Lab.JellyfinUrl + playlist), next).PathAndQuery;
        }

        var segment = await GetBytesAsync(playlist);
        Assert.Equal(0x47, segment[0]); // Every packet of an MPEG transport stream begins with this byte.
        Evidence($"playback: {direct.Length} bytes of the file itself, and a converted segment of {segment.Length} bytes");

        async Task<byte[]> GetBytesAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Lab.JellyfinUrl + path);
            request.Headers.TryAddWithoutValidation("Authorization", $"MediaBrowser Token=\"{token}\"");
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var response = await Lab.Http.SendAsync(request, limit.Token);
            Assert.True(response.IsSuccessStatusCode, $"{path.Split('?')[0]}: {(int)response.StatusCode}");
            return await response.Content.ReadAsByteArrayAsync(limit.Token);
        }
    }

    private async Task ScanAsync()
    {
        var token = await AdminTokenAsync();
        var before = (await Lab.JellyfinAsync(HttpMethod.Get, "/Items/Counts", null, token))!.ToJsonString();
        var started = DateTime.UtcNow;
        await Lab.JellyfinAsync(HttpMethod.Post, "/Library/Refresh", null, token);
        for (var limit = started.AddSeconds(60); ; await Task.Delay(200))
        {
            var task = (await Lab.JellyfinAsync(HttpMethod.Get, "/ScheduledTasks", null, token))!.AsArray()
                .Single(t => Text(t!["Key"]) == "RefreshLibrary")!;
            if (Text(task["State"]) == "Idle" && task["LastExecutionResult"] is { } result
                && DateTime.Parse(Text(result["EndTimeUtc"]), null, System.Globalization.DateTimeStyles.AdjustToUniversal) > started)
            {
                Assert.Equal("Completed", Text(result["Status"]));
                break;
            }

            Assert.True(DateTime.UtcNow < limit, "The library scan did not end.");
        }

        Assert.Equal(before, (await Lab.JellyfinAsync(HttpMethod.Get, "/Items/Counts", null, token))!.ToJsonString());
        Evidence($"library scan: completed, the library is the same: {before}");
    }
}

/// <summary>Runs on the old version again, with the backup from before the update.</summary>
[Trait("Lab", "AfterRestore")]
public class AfterRestoreTests(ITestOutputHelper output) : UpdateTest(output)
{
    [Fact]
    public async Task The_backup_works_and_a_sync_brings_it_up_to_date()
    {
        var file = await ReadAsync();
        var (member, closed) = (file["member"]!, file["closed"]!);
        var user = Text(member["user"]);
        AssertSame(file["before"]!, await SnapshotAsync(user));
        await AssertSessionsAsync(file);
        await AssertPasswordsAsync(file);

        // This person got access back after the backup was made. The backup does not know it until Pocket ID syncs.
        Assert.True(await IsDisabledAsync(Text(closed["user"])));
        await SyncNowAsync(Text(file["provider"]));
        Assert.False(await IsDisabledAsync(Text(closed["user"])));
        using var browser = await OpenBrowserAsync(Text(member["subject"]));
        Assert.Equal(user, (await browser.SignInAsync()).UserId);
        Evidence("backup restored: everything as before the update, passwords and sessions too; \"Sync now\" brought in what changed since, and signing in works");
    }
}

/// <summary>Runs after the plugin was installed from a catalogue into a Jellyfin that never had it.</summary>
[Trait("Lab", "Installed")]
public class InstalledTests(ITestOutputHelper output) : UpdateTest(output)
{
    [Fact]
    public async Task The_installed_plugin_has_its_page_and_signs_people_in()
    {
        var token = await AdminTokenAsync();
        var pages = await Lab.JellyfinAsync(HttpMethod.Get, "/web/ConfigurationPages?enableInMainMenu=true", null, token);
        Assert.Contains(pages!.AsArray(), p => Text(p!["DisplayName"]) == "Pocket ID");
        Assert.Contains("data-role=\"page\"", Text(await Lab.JellyfinAsync(HttpMethod.Get, "/web/ConfigurationPage?name=PocketId")), StringComparison.Ordinal);

        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (id, session) = await browser.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(session));
        Assert.Equal(person.Name, Text((await GetUserAsync(id))["Name"]));
        Evidence("installed from the catalogue: active, with its page in the dashboard, and somebody new signed in");
    }
}
