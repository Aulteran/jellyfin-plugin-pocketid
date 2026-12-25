using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>Signing in with the real Pocket ID and the real Jellyfin.</summary>
[Trait("Lab", "Plugin")]
public class SignInTests(ITestOutputHelper output) : SignInTest(output)
{
    [Fact]
    public async Task A_new_person_gets_an_account_and_a_working_session()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, token) = await browser.SignInAsync();

        var me = (await Lab.JellyfinAsync(HttpMethod.Get, "/Users/Me", null, token))!;
        Assert.Equal(userId, Text(me["Id"]));
        Assert.Equal(person.Name, Text(me["Name"]));
        Assert.True(me["HasPassword"]!.GetValue<bool>());
        var policy = me["Policy"]!;
        Assert.False(policy["IsAdministrator"]!.GetValue<bool>());
        Assert.False(policy["IsDisabled"]!.GetValue<bool>());
        Assert.True(policy["EnableAllFolders"]!.GetValue<bool>());
        var libraries = (await Lab.JellyfinAsync(HttpMethod.Get, "/UserViews", null, token))!["Items"]!.AsArray();
        Assert.Equal(2, libraries.Count);

        using var noPassword = await Lab.JellyfinLoginAsync(person.Name, string.Empty);
        Assert.Equal(HttpStatusCode.Unauthorized, noPassword.StatusCode);

        var again = await browser.SignInAsync();
        Assert.Equal(userId, again.UserId);
        Evidence("first sign-in: ordinary enabled account, all libraries, session works on /Users/Me; empty password 401; second sign-in: same account");
    }

    [Fact]
    public async Task Two_simultaneous_first_sign_ins_make_one_account()
    {
        var person = await CreatePersonAsync();
        using var one = await OpenBrowserAsync(person.Id);
        using var two = await OpenBrowserAsync(person.Id);
        var results = await Task.WhenAll(one.SignInAsync(), two.SignInAsync());
        Assert.Equal(results[0].UserId, results[1].UserId);
        Assert.NotEqual(results[0].Token, results[1].Token);
    }

    [Fact]
    public async Task An_account_disabled_by_hand_stays_disabled()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, _) = await browser.SignInAsync();
        await SetPolicyAsync(userId, "IsDisabled", true);
        var (status, page) = await browser.GoAsync();
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("Account disabled", page, StringComparison.Ordinal);
        Assert.True((await GetUserAsync(userId))["Policy"]!["IsDisabled"]!.GetValue<bool>());
        Evidence("disabled in Jellyfin: 403 page, still disabled afterwards");
    }

    [Fact]
    public async Task The_access_schedule_is_kept()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, _) = await browser.SignInAsync();
        // Jellyfin compares with local time. This hour is always far from now.
        var hour = DateTime.Now.Hour < 12 ? 20 : 4;
        await SetPolicyAsync(userId, "AccessSchedules", Schedule(hour, hour + 1));
        Assert.Equal((HttpStatusCode.Forbidden, "schedule"), await RefusalAsync(browser));

        await SetPolicyAsync(userId, "AccessSchedules", Schedule(0, 24));
        await browser.SignInAsync();
        Evidence("outside the schedule: 403 schedule; inside: signed in");

        static JsonArray Schedule(int start, int end) =>
            [new JsonObject { ["DayOfWeek"] = "Everyday", ["StartHour"] = start, ["EndHour"] = end }];
    }

    [Fact]
    public async Task The_remote_access_permission_is_kept()
    {
        var person = await CreatePersonAsync();
        using var outside = await OpenBrowserAsync(person.Id, Outside);
        var (userId, _) = await outside.SignInAsync();
        var sessions = await Lab.JellyfinAsync(HttpMethod.Get, "/Sessions", null, await Lab.JellyfinAdminTokenAsync());
        var session = Assert.Single(sessions!.AsArray(), s => Text(s!["DeviceId"]) == outside.DeviceId);
        Assert.Equal(Outside, Text(session!["RemoteEndPoint"]));

        await SetPolicyAsync(userId, "EnableRemoteAccess", false);
        Assert.Equal((HttpStatusCode.Forbidden, "remote_access"), await RefusalAsync(outside));
        using var inside = await OpenBrowserAsync(person.Id);
        await inside.SignInAsync();
        Evidence($"without the permission: 403 from {Outside} behind the known proxy, signed in from localhost");
    }

    [Fact]
    public async Task The_plugin_checks_the_group_itself()
    {
        // A second group may use the Pocket ID client, so Pocket ID lets its members through.
        var person = await CreatePersonAsync(inGroup: false);
        var name = NewName("other-group");
        var group = Text((await Lab.PocketIdAsync(HttpMethod.Post, "/admin/user-groups", new { name, friendlyName = name }))!["id"]);
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/user-groups/{group}/users", new { userIds = new[] { person.Id } });
        await AllowGroupsAsync(Lab.GroupId, group);
        try
        {
            using var browser = await OpenBrowserAsync(person.Id);
            var (status, page) = await browser.GoAsync();
            Assert.Equal(HttpStatusCode.Forbidden, status);
            Assert.Contains("does not have access to Jellyfin", page, StringComparison.Ordinal);
            Assert.DoesNotContain(await JellyfinUsersAsync(), u => u == person.Name);

            await SetGroupAsync(person.Id, member: true);
            var (userId, _) = await browser.SignInAsync();
            await SetGroupAsync(person.Id, member: false);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GoAsync()).Status);
            Assert.False((await GetUserAsync(userId))["Policy"]!["IsDisabled"]!.GetValue<bool>());
            Evidence("Pocket ID let the person through and the plugin refused; in the group: signed in; out again: refused");
        }
        finally
        {
            await AllowGroupsAsync(Lab.GroupId);
            await Lab.PocketIdAsync(HttpMethod.Delete, $"/admin/user-groups/{group}");
        }

        Task AllowGroupsAsync(params string[] groups) => Lab.PocketIdAsync(
            HttpMethod.Put, $"/admin/clients/{Lab.ClientId}/allowed-user-groups", new { userGroupIds = groups });
    }

    [Theory]
    [InlineData("ES256", true)]
    [InlineData("ES384", true)]
    [InlineData("PS256", true)]
    [InlineData("ML-DSA-65", false)]
    public async Task Pocket_IDs_other_signing_algorithms_work_or_are_refused_clearly(string algorithm, bool supported)
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        await SetAlgorithmAsync(algorithm);
        try
        {
            if (supported)
            {
                await browser.SignInAsync();
            }
            else
            {
                var (status, page) = await browser.GoAsync();
                Assert.Equal(HttpStatusCode.Forbidden, status);
                Assert.Contains("could not confirm the answer from Pocket ID", page, StringComparison.Ordinal);
                Assert.Contains(
                    "Pocket ID sign-in refused: id_token_algorithm_not_supported", await LogAsync(), StringComparison.Ordinal);
            }
        }
        finally
        {
            await SetAlgorithmAsync(string.Empty);
        }

        // A key of an unknown kind among the published keys does not disturb the others.
        using var other = await OpenBrowserAsync(person.Id);
        await other.SignInAsync();
        Evidence($"{algorithm}: {(supported ? "signed in" : "refused as not supported")}; RS256 works afterwards");
    }

    [Fact]
    public async Task A_username_clash_takes_nothing_over_and_an_administrator_decides()
    {
        var admin = await Lab.JellyfinAdminTokenAsync();
        var person = await CreatePersonAsync();
        var password = Guid.NewGuid().ToString();
        var existing = Text((await Lab.JellyfinAsync(
            HttpMethod.Post, "/Users/New", new { Name = person.Name.ToUpperInvariant(), Password = password }, admin))!["Id"]);
        var before = (await GetUserAsync(existing)).ToJsonString();
        using var browser = await OpenBrowserAsync(person.Id);
        var (status, page) = await browser.GoAsync();
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("An administrator has to help", page, StringComparison.Ordinal);
        Assert.Equal(before, (await GetUserAsync(existing)).ToJsonString());
        Assert.Single(await JellyfinUsersAsync(), n => n.Equals(person.Name, StringComparison.OrdinalIgnoreCase));
        var waiting = Assert.Single((await AdminAsync(HttpMethod.Get, "waiting"))!.AsArray(), w => Text(w!["subject"]) == person.Id);
        Assert.Equal("UsernameTaken", Text(waiting!["reason"]));

        await AdminAsync(HttpMethod.Post, "waiting/create", new { subject = person.Id, username = person.Name + "-2" });
        var (userId, token) = await browser.SignInAsync();
        Assert.NotEqual(existing, userId);
        Assert.Equal(person.Name + "-2", Text((await GetUserAsync(userId))["Name"]));

        // Then the administrator changes their mind and gives the person the existing account.
        await AdminAsync(HttpMethod.Delete, $"links/{userId}");
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(token));
        await AdminAsync(HttpMethod.Put, $"links/{existing}", new { subject = person.Id });
        Assert.Equal(existing, (await browser.SignInAsync()).UserId);
        using var login = await Lab.JellyfinLoginAsync(person.Name, password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Evidence("clash: 409 page, existing account byte for byte unchanged; resolved with a new name, then by unlinking (token 401) and linking");
    }

    [Fact]
    public async Task A_user_links_their_own_account_and_keeps_everything()
    {
        var admin = await Lab.JellyfinAdminTokenAsync();
        var person = await CreatePersonAsync();
        var user = await CreateJellyfinUserAsync(admin, null);
        await SetPolicyAsync(user.Id, "EnableAllFolders", false);
        using var login = await Lab.JellyfinLoginAsync(user.Name, user.Password);
        var token = Text(JsonNode.Parse(await login.Content.ReadAsStringAsync())!["AccessToken"]);
        var before = (await GetUserAsync(user.Id))["Policy"]!.ToJsonString();

        using var browser = await OpenBrowserAsync(person.Id);
        var start = await browser.BeginLinkAsync(token);
        Assert.Equal($"{Lab.JellyfinUrl}/PocketId/start?link=true", start);
        var (status, page) = await browser.GoAsync("?link=true");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(person.Name, page, StringComparison.Ordinal);
        Assert.Contains(user.Name, page, StringComparison.Ordinal);
        var (completed, body) = await browser.CompleteAsync(page, password: user.Password);
        Assert.Equal(HttpStatusCode.OK, completed);
        Assert.Null(body["accessToken"]);

        Assert.Equal(user.Id, (await browser.SignInAsync()).UserId);
        Assert.Equal(before, (await GetUserAsync(user.Id))["Policy"]!.ToJsonString());
        Assert.DoesNotContain(await JellyfinUsersAsync(), n => n == person.Name);
        Evidence("password session + Pocket ID session + password again in one browser: linked; name and policy unchanged");
    }

    [Fact]
    public async Task The_recovery_administrator_is_never_linked()
    {
        var recovery = Text((await AdminAsync(HttpMethod.Get, "settings"))!["recoveryAdminId"]);
        var person = await CreatePersonAsync();
        var admin = await Lab.JellyfinAdminTokenAsync();
        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(
            HttpMethod.Put, $"/PocketId/admin/links/{recovery}", new { subject = person.Id }, admin));
    }

    [Fact]
    public async Task Only_Jellyfin_administrators_reach_the_admin_endpoints()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (_, token) = await browser.SignInAsync();
        foreach (var path in new[] { "status", "settings", "links", "waiting" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(HttpMethod.Get, "/PocketId/admin/" + path, null, null));
            Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Get, "/PocketId/admin/" + path, null, token));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(HttpMethod.Post, "/PocketId/link", new { }, null));
        Evidence("anonymous 401, ordinary user 403");
    }

    [Fact]
    public async Task The_client_secret_does_not_come_back_from_any_endpoint()
    {
        var admin = await Lab.JellyfinAdminTokenAsync();
        var plugins = await Lab.JellyfinAsync(HttpMethod.Get, "/Plugins", null, admin);
        var id = Text(plugins!.AsArray().Single(p => Text(p!["Name"]) == "Pocket ID for Jellyfin (unofficial)")!["Id"]);
        var generic = await Lab.JellyfinAsync(HttpMethod.Get, $"/Plugins/{id}/Configuration", null, admin);
        Assert.Equal("{}", generic!.ToJsonString());
        foreach (var path in new[] { "status", "settings", "links", "waiting" })
        {
            Assert.DoesNotContain(Lab.ClientSecret, (await AdminAsync(HttpMethod.Get, path))!.ToJsonString(), StringComparison.Ordinal);
        }

        Evidence("Jellyfin's own /Plugins/{id}/Configuration returns {} and the plugin's endpoints leave the secret out");
    }

    [Fact]
    public async Task Z_A_session_is_left_for_the_test_after_the_restart()
    {
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (userId, token) = await browser.SignInAsync();
        await File.WriteAllTextAsync(
            RestartFile, new JsonObject { ["person"] = person.Id, ["user"] = userId, ["token"] = token }.ToJsonString());
    }

    private static async Task<(HttpStatusCode Status, string Error)> RefusalAsync(JellyfinBrowser browser)
    {
        var (status, page) = await browser.GoAsync();
        Assert.True(status == HttpStatusCode.OK, page);
        var (refused, body) = await browser.CompleteAsync(page);
        return (refused, Text(body["error"]));
    }

    private async Task<List<string>> JellyfinUsersAsync() =>
        [.. (await Lab.JellyfinAsync(HttpMethod.Get, "/Users", null, await Lab.JellyfinAdminTokenAsync()))!
            .AsArray().Select(u => Text(u!["Name"]))];

    private async Task SetAlgorithmAsync(string algorithm)
    {
        var client = (await Lab.PocketIdAsync(HttpMethod.Get, $"/admin/clients/{Lab.ClientId}"))!.DeepClone();
        client["tokenSigningAlg"] = algorithm;
        await Lab.PocketIdAsync(HttpMethod.Put, $"/admin/clients/{Lab.ClientId}", client);
    }

    private async Task<string> LogAsync()
    {
        // Jellyfin has the file open for writing.
        var file = new FileStream(
            Path.Combine(Lab.Data, "run", "jellyfin.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        return await reader.ReadToEndAsync();
    }
}
