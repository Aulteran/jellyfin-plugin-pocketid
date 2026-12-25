using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Base for tests in which the real Pocket ID syncs to the plugin.</summary>
public abstract class ScimTest(ITestOutputHelper output, bool keepLinks = false) : SignInTest(output), IAsyncLifetime
{
    private string? _provider;

    /// <summary>Gets the file that carries one person from the round before to the round after.</summary>
    protected string StoppedFile => Path.Combine(Lab.Data, "run", "scim-stopped.json");

    protected string Token { get; private set; } = string.Empty;

    private protected ScimRecorder Recorder { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Recorder = await ScimRecorder.StartAsync(Lab);
        // People from other tests would be in the way: whoever signed in a minute ago appears in the middle of this one.
        await SetMembersAsync();
        foreach (var link in keepLinks ? [] : (await AdminAsync(HttpMethod.Get, "links"))!.AsArray())
        {
            await AdminAsync(HttpMethod.Delete, $"links/{Text(link!["userId"])}");
        }

        await ConnectAsync(Recorder.Endpoint);
    }

    public async Task DisposeAsync()
    {
        await DisconnectAsync();
        await Recorder.DisposeAsync();
    }

    /// <summary>Makes a new token in the plugin and gives it to Pocket ID.</summary>
    protected async Task ConnectAsync(string endpoint, bool skipGroups = false)
    {
        await DisconnectAsync();
        Token = Text((await AdminAsync(HttpMethod.Post, "scim/token"))!["token"]);
        using (var browser = new JellyfinBrowser(Lab))
        {
            browser.Remember(Token);
        }

        _provider = Text((await Lab.PocketIdAsync(
            HttpMethod.Post, "/admin/scim/service-provider", new { endpoint, token = Token, clientId = Lab.ClientId, skipGroups }))!["id"]);
    }

    protected Task SetMembersAsync(params string[] people) => Lab.PocketIdAsync(
        HttpMethod.Put, $"/admin/user-groups/{Lab.GroupId}/users", new { userIds = people });

    /// <summary>Does what "Sync now" does and returns every change that was sent, with the status of the answer.</summary>
    protected async Task<List<string>> SyncAsync(bool succeeds = true)
    {
        var worked = true;
        try
        {
            await Lab.PocketIdAsync(HttpMethod.Post, $"/admin/scim/service-provider/{_provider}/sync");
        }
        catch (HttpRequestException)
        {
            worked = false;
        }

        // A sync that Pocket ID started by itself in the meantime counts too.
        var changes = Recorder.Take().Where(e => e.Method != "GET").Select(e => $"{e.Method} {e.Path} {e.Status}").ToList();
        Assert.True(worked == succeeds, $"Sync worked: {worked}. {string.Join(", ", changes)}");
        return changes;
    }

    /// <summary>Syncs, and then counts the changes of a second sync, which must be none.</summary>
    protected async Task<List<string>> SyncTwiceAsync()
    {
        var changes = await SyncAsync();
        Assert.Empty(await SyncAsync());
        return changes;
    }

    /// <summary>Changes a Pocket ID user as its page does: everything is sent.</summary>
    protected async Task ChangePersonAsync(string id, string name, JsonNode value)
    {
        var person = (await Lab.PocketIdAsync(HttpMethod.Get, $"/admin/users/{id}"))!.DeepClone();
        person[name] = value;
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/users/{id}", person);
    }

    protected async Task<JsonNode?> FindUserAsync(string name) =>
        (await Lab.JellyfinAsync(HttpMethod.Get, "/Users", null, await Lab.JellyfinAdminTokenAsync()))!
            .AsArray().FirstOrDefault(u => Text(u!["Name"]).Equals(name, StringComparison.OrdinalIgnoreCase));

    protected async Task<bool> IsDisabledAsync(string userId) => (bool)(await GetUserAsync(userId))["Policy"]!["IsDisabled"]!;

    protected async Task<JsonNode> LinkOfAsync(string userId) =>
        (await AdminAsync(HttpMethod.Get, "links"))!.AsArray().Single(l => Guid.Parse(Text(l!["userId"])) == Guid.Parse(userId))!;

    private async Task DisconnectAsync()
    {
        if (_provider is { } id)
        {
            _provider = null;
            await Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/scim/service-provider/{id}");
        }
    }
}

/// <summary>Real syncs of the real Pocket ID, started as "Sync now" does.</summary>
[Trait("Lab", "Scim")]
public class ScimTests(ITestOutputHelper output) : ScimTest(output)
{
    [Fact]
    public async Task The_whole_cycle_keeps_one_account_with_its_libraries_and_history()
    {
        // A new token each time: signing in again from the same device ends the one before.
        var local = await CreateJellyfinUserAsync(await Lab.JellyfinAdminTokenAsync(), null);
        var others = await OtherUsersAsync(null);
        var person = await CreatePersonAsync();
        var group = $"/Groups/{Lab.GroupId}";

        var changes = await SyncTwiceAsync();
        Assert.Contains("POST /Users 201", changes);
        var user = (await FindUserAsync(person.Name))!;
        var id = Text(user["Id"]);
        Assert.True((bool)user["Policy"]!["EnableAllFolders"]!);
        Assert.False((bool)user["Policy"]!["IsAdministrator"]!);
        Assert.False(await IsDisabledAsync(id));
        using (var noPassword = await Lab.JellyfinLoginAsync(person.Name, string.Empty))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, noPassword.StatusCode);
        }

        // An administrator limits the libraries, and the person watches something.
        var folder = Text((await Lab.JellyfinAsync(HttpMethod.Get, "/Library/VirtualFolders", null, await Lab.JellyfinAdminTokenAsync()))!.AsArray()
            .First(f => (string?)f!["CollectionType"] == "movies")!["ItemId"]);
        var policy = (await GetUserAsync(id))["Policy"]!.DeepClone();
        policy["EnableAllFolders"] = false;
        policy["EnabledFolders"] = new JsonArray(folder);
        await Lab.JellyfinAsync(HttpMethod.Post, $"/Users/{id}/Policy", policy, await Lab.JellyfinAdminTokenAsync());
        using var browser = await OpenBrowserAsync(person.Id);
        var token = (await browser.SignInAsync()).Token;
        var film = Text((await Lab.JellyfinAsync(
            HttpMethod.Get, $"/Items?userId={id}&recursive=true&includeItemTypes=Movie", null, token))!["Items"]![0]!["Id"]);
        await Lab.JellyfinAsync(HttpMethod.Post, $"/UserPlayedItems/{film}?userId={id}", null, token);
        await Lab.JellyfinAsync(HttpMethod.Post, $"/UserFavoriteItems/{film}?userId={id}", null, token);
        var keptPolicy = await PolicyAsync();
        var history = await HistoryAsync();
        Assert.Contains("\"Played\":true", history, StringComparison.Ordinal);
        Assert.Empty(await SyncAsync());

        await ChangePersonAsync(person.Id, "disabled", true);
        Assert.Equal([$"PUT /Users/{person.Id} 200"], await SyncTwiceAsync());
        await AssertClosedAsync("Disabled");

        await ChangePersonAsync(person.Id, "disabled", false);
        Assert.Equal([$"PUT /Users/{person.Id} 200"], await SyncTwiceAsync());
        await AssertOpenAsync();

        await SetMembersAsync();
        Assert.Equal([$"DELETE /Users/{person.Id} 204", $"PUT {group} 200"], await SyncTwiceAsync());
        await AssertClosedAsync("Removed");

        await SetMembersAsync(person.Id);
        Assert.Equal(["POST /Users 201", $"PUT {group} 200"], await SyncTwiceAsync());
        await AssertOpenAsync();

        await Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/users/{person.Id}");
        await SyncTwiceAsync();
        await AssertClosedAsync("Removed");

        Assert.Equal(others, await OtherUsersAsync(id));
        Assert.Contains(local.Id, others, StringComparison.Ordinal);
        Evidence("added, disabled, enabled, removed, added again, deleted: same account, same libraries, same history; "
            + "each second sync sent 0 changes; every other Jellyfin user byte for byte unchanged");

        async Task AssertOpenAsync()
        {
            Assert.False(await IsDisabledAsync(id));
            Assert.Equal(keptPolicy, await PolicyAsync());
            Assert.Equal(history, await HistoryAsync());
            // Pocket ID ended its own session when it disabled the person.
            using var next = await OpenBrowserAsync(person.Id);
            token = (await next.SignInAsync()).Token;
        }

        async Task AssertClosedAsync(string access)
        {
            Assert.True(await IsDisabledAsync(id));
            Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(token));
            Assert.Equal(access, Text((await LinkOfAsync(id))["access"]));
            Assert.Equal(keptPolicy, await PolicyAsync());
            Assert.Equal(history, await HistoryAsync());
        }

        async Task<string> PolicyAsync()
        {
            var now = (await GetUserAsync(id))["Policy"]!.DeepClone().AsObject();
            now.Remove("IsDisabled");
            return now.ToJsonString();
        }

        async Task<string> HistoryAsync() =>
            (await Lab.JellyfinAsync(HttpMethod.Get, $"/UserItems/{film}/UserData?userId={id}", null, await Lab.JellyfinAdminTokenAsync()))!.ToJsonString();

        async Task<string> OtherUsersAsync(string? except)
        {
            // The administrator of these tests signs in all the time, and the accounts of other tests are linked.
            var linked = (await AdminAsync(HttpMethod.Get, "links"))!.AsArray().Select(l => Guid.Parse(Text(l!["userId"]))).ToList();
            return string.Join('\n', (await Lab.JellyfinAsync(HttpMethod.Get, "/Users", null, await Lab.JellyfinAdminTokenAsync()))!.AsArray()
                .Where(u => Text(u!["Id"]) != except && !linked.Contains(Guid.Parse(Text(u["Id"]))))
                .Select(u => u!.DeepClone().AsObject())
                .Select(u =>
                {
                    u.Remove("LastLoginDate");
                    u.Remove("LastActivityDate");
                    return u.ToJsonString();
                }));
        }
    }

    [Fact]
    public async Task What_Pocket_ID_sends_is_what_the_plugin_expects_and_gives_back()
    {
        var person = await CreatePersonAsync();
        await Lab.PocketIdAsync(HttpMethod.Post, $"/admin/scim/service-provider/{await ProviderAsync()}/sync");
        var seen = Recorder.Take();
        Assert.Equal(["GET", "GET", "POST"], seen.Take(3).Select(e => e.Method));
        Assert.StartsWith("/Users?", seen[0].Path, StringComparison.Ordinal);
        Assert.StartsWith("/Groups?", seen[1].Path, StringComparison.Ordinal);
        Assert.All(seen, e => Assert.Equal("application/scim+json", e.Accept));
        Assert.All(seen.Where(e => e.Body is not null), e => Assert.Equal("application/scim+json", e.ContentType));
        var sent = seen.Single(e => e.Method == "POST" && e.Path == "/Users").Body!;
        Assert.Equal(person.Id, Text(sent["externalId"]));
        var group = seen.Single(e => e.Path.StartsWith("/Groups", StringComparison.Ordinal) && e.Method is "POST" or "PUT").Body!;
        Assert.Equal(Lab.GroupId, Text(group["externalId"]));
        Assert.Equal(person.Id, Text(Assert.Single(group["members"]!.AsArray())!["value"]));

        await SyncAsync();
        await Lab.PocketIdAsync(HttpMethod.Post, $"/admin/scim/service-provider/{await ProviderAsync()}/sync");
        var listed = Assert.Single(Recorder.Take().First(e => e.Path.StartsWith("/Users", StringComparison.Ordinal)).Answer!["Resources"]!.AsArray())!
            .DeepClone().AsObject();
        listed.Remove("id");
        listed.Remove("meta");
        Assert.True(JsonNode.DeepEquals(sent, listed), "The listed user is not what was sent.");
        Evidence($"a sync asks {seen[0].Path} and {seen[1].Path}; a user is {Mask(sent)}; the group is {Mask(group)}; the list returns the same");

        string Mask(JsonNode node) => node.ToJsonString()
            .Replace(person.Id, "USER-ID", StringComparison.Ordinal).Replace(Lab.GroupId, "GROUP-ID", StringComparison.Ordinal)
            .Replace(person.Name, "NAME", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_username_changes_nothing_in_Jellyfin()
    {
        var person = await CreatePersonAsync();
        await SyncTwiceAsync();
        var before = Text((await FindUserAsync(person.Name))!["Id"]);
        await ChangePersonAsync(person.Id, "username", person.Name + "-new");
        Assert.Equal([$"PUT /Users/{person.Id} 200"], await SyncTwiceAsync());
        Assert.Equal(person.Name, Text((await GetUserAsync(before))["Name"]));
        Assert.Null(await FindUserAsync(person.Name + "-new"));
        Assert.Equal(person.Name + "-new", Text((await LinkOfAsync(before))["username"]));
        Evidence("renamed in Pocket ID: one PUT, still linked, Jellyfin name unchanged");
    }

    [Fact]
    public async Task Someone_who_signed_in_first_is_recognised_and_stays_signed_in()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (id, token) = await browser.SignInAsync();
        await SyncTwiceAsync();
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(token));
        Assert.Equal(id, Text((await FindUserAsync(person.Name))!["Id"]));
        Assert.Equal("Granted", Text((await LinkOfAsync(id))["access"]));
        Evidence("signed in before the first sync: same account, session still works");
    }

    [Fact]
    public async Task An_account_disabled_by_hand_stays_disabled_through_the_whole_cycle()
    {
        var person = await CreatePersonAsync();
        await SyncTwiceAsync();
        var id = Text((await FindUserAsync(person.Name))!["Id"]);
        await SetPolicyAsync(id, "IsDisabled", true);
        await ChangePersonAsync(person.Id, "disabled", true);
        await SyncTwiceAsync();
        await ChangePersonAsync(person.Id, "disabled", false);
        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(id));
        await SetMembersAsync();
        await SyncTwiceAsync();
        await SetMembersAsync(person.Id);
        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(id));
        Evidence("disabled by hand, then disabled, enabled, removed and added in Pocket ID: still disabled");
    }

    /// <summary>Jellyfin 12.0 has no event for this, so it shows that the plugin sees the change in another way.</summary>
    [Fact]
    public async Task Whoever_enables_a_closed_account_by_hand_decides_about_it_from_then_on()
    {
        var one = await CreatePersonAsync();
        var two = await CreatePersonAsync();
        await SyncTwiceAsync();
        var (first, second) = (Text((await FindUserAsync(one.Name))!["Id"]), Text((await FindUserAsync(two.Name))!["Id"]));
        await ChangePersonAsync(one.Id, "disabled", true);
        await ChangePersonAsync(two.Id, "disabled", true);
        await SyncTwiceAsync();
        Assert.True((bool)(await LinkOfAsync(first))["disabledByPlugin"]!);

        await SetPolicyAsync(first, "IsDisabled", false);
        Assert.False((bool)(await LinkOfAsync(first))["disabledByPlugin"]!);
        await SetPolicyAsync(first, "IsDisabled", true);
        for (var i = 0; i < 3; i++)
        {
            // Another setting. The account is still closed by the plugin.
            await SetPolicyAsync(second, "EnableAllFolders", i % 2 == 1);
        }

        await ChangePersonAsync(one.Id, "disabled", false);
        await ChangePersonAsync(two.Id, "disabled", false);
        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(first));
        Assert.False(await IsDisabledAsync(second));

        // Without access, being enabled by hand lasts only until the next sync.
        await SetMembersAsync(one.Id);
        await SyncTwiceAsync();
        await SetPolicyAsync(second, "IsDisabled", false);
        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(second));
        Evidence("enabled and disabled by hand: stays disabled; other settings changed three times: enabled again by the sync; "
            + "enabled by hand without access: disabled by the next sync");
    }

    [Fact]
    public async Task An_administrator_who_loses_access_is_signed_out_and_keeps_the_account()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (id, token) = await browser.SignInAsync();
        await SetPolicyAsync(id, "IsAdministrator", true);
        await SyncTwiceAsync();
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(token));
        await SetMembersAsync();
        await SyncTwiceAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(token));
        Assert.False(await IsDisabledAsync(id));
        Assert.True((bool)(await GetUserAsync(id))["Policy"]!["IsAdministrator"]!);
        Assert.Single((await AdminAsync(HttpMethod.Get, "warnings"))!.AsArray(), w => Guid.Parse(Text(w!["userId"])) == Guid.Parse(id));
        await Assert.ThrowsAnyAsync<Exception>(() => browser.SignInAsync());

        await SetMembersAsync(person.Id);
        await SyncTwiceAsync();
        Assert.Empty((await AdminAsync(HttpMethod.Get, "warnings"))!.AsArray());
        await browser.SignInAsync();
        Evidence("administrator removed: token 401, still enabled and administrator, warning stored, sign-in refused; back in the group: warning gone");
    }

    [Fact]
    public async Task What_is_open_closes_when_access_is_lost()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, token) = await browser.SignInAsync();
        await SyncTwiceAsync();
        var television = await QuickConnectAsync(token);
        using var socket = NewSocket();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var address = $"{Lab.JellyfinUrl.Replace("http:", "ws:", StringComparison.Ordinal)}/socket";
        await socket.ConnectAsync(new Uri(address), limit.Token);
        var messages = 0;
        var closed = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            try
            {
                while ((await socket.ReceiveAsync(buffer, limit.Token)).MessageType != WebSocketMessageType.Close)
                {
                    Interlocked.Increment(ref messages);
                }
            }
            catch (WebSocketException)
            {
                // Jellyfin drops the connection.
            }
        });
        while (Volatile.Read(ref messages) == 0)
        {
            await Task.Delay(50, limit.Token);
        }

        await SetMembersAsync();
        Assert.False(closed.IsCompleted);
        await SyncAsync();
        await closed;
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(token));
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(television));
        using var again = NewSocket();
        await Assert.ThrowsAsync<WebSocketException>(() => again.ConnectAsync(new Uri(address), limit.Token));
        Evidence("access removed: the open web socket is closed and a new one is refused, and a TV let in with Quick Connect is signed out");

        ClientWebSocket NewSocket()
        {
            // Not in the address, which Jellyfin writes to its log here.
            var made = new ClientWebSocket();
            made.Options.Proxy = null;
            made.Options.SetRequestHeader(
                "Authorization", $"MediaBrowser Token=\"{token}\", Client=\"Lab\", Device=\"Lab\", DeviceId=\"{browser.DeviceId}\", Version=\"1\"");
            return made;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_username_clash_waits_until_an_administrator_decides(bool link)
    {
        var admin = await Lab.JellyfinAdminTokenAsync();
        var person = await CreatePersonAsync();
        var other = await CreatePersonAsync();
        var existing = Text((await Lab.JellyfinAsync(
            HttpMethod.Post, "/Users/New", new { Name = person.Name.ToUpperInvariant(), Password = Guid.NewGuid().ToString() }, admin))!["Id"]);
        var before = (await GetUserAsync(existing)).ToJsonString();
        var changes = await SyncAsync(succeeds: false);
        Assert.Contains(changes, c => c.EndsWith(" 409", StringComparison.Ordinal));
        Assert.Equal(before, (await GetUserAsync(existing)).ToJsonString());
        Assert.NotNull(await FindUserAsync(other.Name));
        Assert.Single((await AdminAsync(HttpMethod.Get, "waiting"))!.AsArray(), w => Text(w!["subject"]) == person.Id);
        Assert.Equal("SomeoneWaits", Text((await AdminAsync(HttpMethod.Get, "scim"))!["lastFailure"]));

        if (link)
        {
            await AdminAsync(HttpMethod.Put, $"links/{existing}", new { subject = person.Id });
        }
        else
        {
            await AdminAsync(HttpMethod.Post, "waiting/create", new { subject = person.Id, username = person.Name + "-2" });
        }

        await SyncTwiceAsync();
        Assert.Equal(before, (await GetUserAsync(existing)).ToJsonString());
        using var browser = await OpenBrowserAsync(person.Id);
        var id = (await browser.SignInAsync()).UserId;
        Assert.Equal(link, id == existing);
        Evidence($"clash: 409, the other person got in; resolved by {(link ? "linking" : "another name")}: the next sync succeeded");
    }

    [Fact]
    public async Task Only_the_configured_group_counts_whatever_the_client_is_open_to()
    {
        var member = await CreatePersonAsync();
        var outsider = await CreatePersonAsync(inGroup: false);
        var name = NewName("other-group");
        // The same friendly name, which is all that Pocket ID sends besides the ID.
        var friendly = Text((await Lab.PocketIdAsync(HttpMethod.Get, $"/admin/user-groups/{Lab.GroupId}"))!["friendlyName"]);
        var group = Text((await Lab.PocketIdAsync(HttpMethod.Post, "/admin/user-groups", new { name, friendlyName = friendly }))!["id"]);
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/user-groups/{group}/users", new { userIds = new[] { outsider.Id } });
        try
        {
            await AllowGroupsAsync(Lab.GroupId, group);
            await SyncAsync();
            Assert.Null(await FindUserAsync(outsider.Name));
            var id = Text((await FindUserAsync(member.Name))!["Id"]);
            var repeated = await SyncAsync();
            Assert.Equal(["POST /Users 200"], repeated);

            await AllowGroupsAsync();
            await SyncTwiceAsync();
            Assert.True(await IsDisabledAsync(id));
            await AllowGroupsAsync(Lab.GroupId);
            await SyncTwiceAsync();
            Assert.False(await IsDisabledAsync(id));
            Evidence("client open to two groups: only the member got an account, and each sync sends the other person once more; "
                + "open to none: the member's account was closed; open to the group again: enabled");
        }
        finally
        {
            await AllowGroupsAsync(Lab.GroupId);
            await Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/user-groups/{group}");
        }

        Task AllowGroupsAsync(params string[] groups) => Lab.PocketIdAsync(
            HttpMethod.Put, $"/admin/clients/{Lab.ClientId}/allowed-user-groups", new { userGroupIds = groups });
    }

    [Fact]
    public async Task Without_groups_nobody_gets_an_account()
    {
        await ConnectAsync(Recorder.Endpoint, skipGroups: true);
        var person = await CreatePersonAsync();
        await SyncAsync();
        await SyncAsync();
        Assert.Null(await FindUserAsync(person.Name));
        Assert.Equal("GroupsNotSent", Text((await AdminAsync(HttpMethod.Get, "scim"))!["lastFailure"]));
        Evidence("Pocket ID set to leave groups out: no account, and a note for the administrator");
    }

    [Fact]
    public async Task Answers_that_get_lost_are_made_up_for()
    {
        var person = await CreatePersonAsync();
        Recorder.Lose = r => r.Method is "POST" or "PUT";
        await SyncAsync(succeeds: false);
        Recorder.Lose = _ => false;
        await SyncTwiceAsync();
        var id = Text((await FindUserAsync(person.Name))!["Id"]);
        await SetMembersAsync();
        Recorder.Lose = r => r.Method is "DELETE" or "PUT";
        await SyncAsync(succeeds: false);
        Assert.True(await IsDisabledAsync(id));
        Recorder.Lose = _ => false;
        await SyncTwiceAsync();
        Assert.True(await IsDisabledAsync(id));
        Evidence("every answer to a change lost once: the next sync repaired it and the one after was quiet");
    }

    [Fact]
    public async Task Pocket_ID_syncs_straight_to_Jellyfin_until_the_token_is_revoked()
    {
        await ConnectAsync(Lab.JellyfinUrl + "/PocketId/scim/v2");
        var person = await CreatePersonAsync();
        await SyncAsync();
        var id = Text((await FindUserAsync(person.Name))!["Id"]);
        var status = (await AdminAsync(HttpMethod.Get, "scim"))!;
        Assert.True((bool)status["isOn"]!);
        Assert.True(DateTimeOffset.UtcNow - DateTimeOffset.Parse(Text(status["lastContactAt"]), null) < TimeSpan.FromMinutes(5));
        Assert.DoesNotContain(Token, status.ToJsonString(), StringComparison.Ordinal);

        await AdminAsync(HttpMethod.Delete, "scim/token");
        await SetMembersAsync();
        await SyncAsync(succeeds: false);
        Assert.False(await IsDisabledAsync(id));
        Assert.False((bool)(await AdminAsync(HttpMethod.Get, "scim"))!["isOn"]!);
        Evidence("without the recorder in between: synced; token revoked: the sync fails and nothing changes");
    }

    [Fact]
    public async Task A_large_group_is_taken_in_quickly()
    {
        const int Count = 60;
        var people = new List<string>();
        for (var i = 0; i < Count; i++)
        {
            people.Add((await CreatePersonAsync(inGroup: false)).Id);
        }

        await SetMembersAsync([.. people]);
        var watch = Stopwatch.StartNew();
        await SyncAsync();
        var first = watch.Elapsed;
        watch.Restart();
        Assert.Empty(await SyncAsync());
        var second = watch.Elapsed;
        await SetMembersAsync();
        watch.Restart();
        await SyncAsync();
        Evidence($"{Count} people: first sync {first.TotalSeconds:F1} s, quiet sync {second.TotalSeconds:F2} s, all removed {watch.Elapsed.TotalSeconds:F1} s");
    }

    private async Task<string> ProviderAsync() =>
        Text((await Lab.PocketIdAsync(HttpMethod.Get, $"/admin/clients/{Lab.ClientId}/scim-service-provider"))!["id"]);
}
