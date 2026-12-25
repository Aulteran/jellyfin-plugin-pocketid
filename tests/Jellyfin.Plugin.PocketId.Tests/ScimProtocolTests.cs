using System.Net;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Scim;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>What the SCIM addresses accept and answer, request by request.</summary>
public sealed class ScimProtocolTests : HostTest
{
    private const string Users = "urn:ietf:params:scim:schemas:core:2.0:User";
    private const string Groups = "urn:ietf:params:scim:schemas:core:2.0:Group";
    private static readonly SyncUser Alice = new("id-alice", "alice");

    public static TheoryData<string, string> Addresses() => new()
    {
        { "GET", "Users" },
        { "GET", "Users/id-alice" },
        { "POST", "Users" },
        { "PUT", "Users/id-alice" },
        { "DELETE", "Users/id-alice" },
        { "GET", "Groups" },
        { "GET", "Groups/group-family" },
        { "POST", "Groups" },
        { "PUT", "Groups/group-family" },
        { "DELETE", "Groups/group-family" },
    };

    [Theory]
    [MemberData(nameof(Addresses))]
    public async Task Without_the_right_token_every_address_gives_the_same_answer(string method, string path)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var before = Host.Store.Current;
        var answers = new HashSet<string>();
        var old = pocketId.Token;
        using (Host.NewSync())
        {
            foreach (var authorization in new[]
            {
                string.Empty, "Bearer", "Bearer ", "Bearer x", "Bearer " + old, "Basic " + old, old, "Bearer " + new string('a', 5000),
            })
            {
                answers.Add(await RefusedAsync(authorization));
            }
        }

        // The hash is what is in the file. It is not the token.
        answers.Add(await RefusedAsync("Bearer " + Host.Store.Current.Scim.TokenHash));
        Assert.Equal(HttpStatusCode.NoContent, await AdminAsync(HttpMethod.Delete, "scim/token"));
        answers.Add(await RefusedAsync("Bearer " + pocketId.Token));
        answers.Add(await RefusedAsync("Bearer "));
        Assert.Equal("""{"schemas":["urn:ietf:params:scim:api:messages:2.0:Error"],"status":"401","detail":"The request is not authorized."}""", Assert.Single(answers));
        Assert.Equal(before.Links.AsEnumerable(), Host.Store.Current.Links);
        Assert.DoesNotContain(old, Host.Log.Text, StringComparison.Ordinal);

        async Task<string> RefusedAsync(string authorization)
        {
            // The body is not even looked at.
            using var response = await pocketId.SendRawAsync(new HttpMethod(method), path, method is "POST" or "PUT" ? "{" : null, authorization);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/scim+json", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
            Assert.Equal(TimeSpan.FromMilliseconds(500), Host.Clock.Waits.Last());
            return await response.Content.ReadAsStringAsync();
        }
    }

    [Fact]
    public async Task When_there_are_too_many_people_only_new_ones_are_refused()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        Host.Issuer.Username = "someone";
        await Browser.SignInAsync(); // Has an account, and has not been sent yet.
        FillUsers(ScimService.MaxUsers - 1);
        var bob = Alice with { Id = "id-bob", Username = "bob" };
        Assert.Equal(HttpStatusCode.Created, (await PostUserAsync(bob)).Status);

        var (status, body) = await PostUserAsync(Alice with { Id = "id-carol", Username = "carol" });
        Assert.Equal(HttpStatusCode.InsufficientStorage, status);
        Assert.Equal("507", (string?)body!["status"]);
        Assert.Equal(ScimProblem.TooMany, Host.Store.Current.Scim.LastFailure!.Problem);
        Assert.Equal(ScimService.MaxUsers, Host.Store.Current.Scim.Users.Length);

        // Everybody who is there is still listed, and can be changed, closed and removed.
        var listed = (await pocketId.SendAsync(HttpMethod.Get, "Users", null)).Body!;
        Assert.Contains(listed["Resources"]!.AsArray(), r => (string?)r!["id"] == Alice.Id);
        Assert.Equal(HttpStatusCode.OK, (await PostUserAsync(bob with { FirstName = "Robert" })).Status);
        Assert.Equal(HttpStatusCode.Created, (await PostUserAsync(Alice with { Id = Host.Issuer.Subject, Username = "someone" })).Status);
        var off = FakePocketIdSync.UserPayload(Alice with { Disabled = true });
        Assert.Equal(HttpStatusCode.OK, (await pocketId.SendAsync(HttpMethod.Put, "Users/" + Alice.Id, off)).Status);
        Assert.True(Host.Jellyfin.FindByName("alice")!.IsDisabled);
        Assert.Equal(HttpStatusCode.NoContent, (await pocketId.SendAsync(HttpMethod.Delete, "Users/" + Alice.Id, null)).Status);

        Task<(HttpStatusCode Status, JsonNode? Body)> PostUserAsync(SyncUser user) =>
            pocketId.SendAsync(HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(user));
    }

    [Fact]
    public async Task When_there_are_too_many_groups_the_chosen_one_still_works()
    {
        using var pocketId = Host.NewSync();
        Host.Store.Update(s => s with
        {
            Scim = s.Scim with { Groups = [.. Enumerable.Range(0, ScimService.MaxGroups).Select(i => new ScimGroup { Id = $"g-{i}", DisplayName = "x", Members = [] })] },
        });
        Assert.Equal(HttpStatusCode.InsufficientStorage, await PostAsync("another"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("g-1", "a", "b"));
        pocketId.Add(Alice);
        await pocketId.SendAsync(HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(Alice));
        Assert.Equal(HttpStatusCode.Created, await PostAsync(PluginHost.GroupId, Alice.Id));
        Assert.NotNull(Host.Jellyfin.FindByName("alice"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(PluginHost.GroupId));
        Assert.True(Host.Jellyfin.FindByName("alice")!.IsDisabled);

        async Task<HttpStatusCode> PostAsync(string id, params string[] members) =>
            (await pocketId.SendAsync(HttpMethod.Post, "Groups", FakePocketIdSync.GroupPayload(id, "Family", members))).Status;
    }

    [Fact]
    public async Task When_the_stored_data_is_very_large_nothing_makes_it_larger()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var many = Enumerable.Range(0, 1_000_000).Select(i => i.ToString("D36", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Host.Store.Update(s => s with
        {
            Scim = s.Scim with { Groups = s.Scim.Groups.Add(new ScimGroup { Id = "large", DisplayName = "x", Members = [.. many] }) },
        });
        Assert.InRange(Host.Store.Size, ScimService.MaxSize, int.MaxValue);
        Assert.Equal(HttpStatusCode.InsufficientStorage, await PostAsync("Users", FakePocketIdSync.UserPayload(Alice with { Id = "id-bob" })));
        Assert.Equal(HttpStatusCode.InsufficientStorage, await PostAsync("Groups", FakePocketIdSync.GroupPayload("another", "x", [])));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("Users", FakePocketIdSync.UserPayload(Alice with { FirstName = "New" })));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("Groups", FakePocketIdSync.GroupPayload(PluginHost.GroupId, "Family", [])));
        Assert.True(Host.Jellyfin.FindByName("alice")!.IsDisabled);
        Assert.Equal(HttpStatusCode.OK, await PostAsync("Groups", FakePocketIdSync.GroupPayload("large", "x", many[..10])));
        Assert.Equal(HttpStatusCode.Created, await PostAsync("Users", FakePocketIdSync.UserPayload(Alice with { Id = "id-bob" })));

        async Task<HttpStatusCode> PostAsync(string path, JsonNode body) => (await pocketId.SendAsync(HttpMethod.Post, path, body)).Status;
    }

    [Fact]
    public async Task Many_wrong_tokens_do_not_keep_the_right_one_out()
    {
        using var pocketId = Host.NewSync();
        var wrong = Enumerable.Range(0, 200).Select(i => Task.Run(async () =>
        {
            using var response = await pocketId.SendRawAsync(HttpMethod.Get, "Users", null, "Bearer wrong" + i);
            return response.StatusCode;
        })).ToList();
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await pocketId.SendAsync(HttpMethod.Get, "Users", null)).Status);
        }

        Assert.All(await Task.WhenAll(wrong), s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        Assert.Single(Host.Log.Text.Split('\n'), l => l.Contains("without the right token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_token_is_strong_shown_once_and_stored_as_a_hash()
    {
        var seen = new HashSet<string>();
        for (var i = 0; i < 3; i++)
        {
            using var response = await Browser.SendAsync(HttpMethod.Post, "/PocketId/admin/scim/token", null, PluginHost.ApiKey);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var token = (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["token"]!;
            Assert.Matches("^[0-9a-f]{64}$", token);
            Assert.True(seen.Add(token));
            Assert.Equal(Secrets.Hash(token), Host.Store.Current.Scim.TokenHash);
        }

        using var status = await Browser.SendAsync(HttpMethod.Get, "/PocketId/admin/scim", null, PluginHost.ApiKey);
        var text = await status.Content.ReadAsStringAsync();
        Assert.All(seen, t => Assert.DoesNotContain(t, text + Host.Log.Text, StringComparison.Ordinal));
        Assert.DoesNotContain(Host.Store.Current.Scim.TokenHash!, text, StringComparison.Ordinal);
        Assert.Equal(Host.PublicUrl + "/PocketId/scim/v2", (string?)JsonNode.Parse(text)!["endpoint"]);
    }

    [Fact]
    public async Task The_admin_page_can_show_the_last_contact_and_the_last_error()
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        Host.Jellyfin.Add("alice");
        await pocketId.SyncAsync();
        await Host.RestartAsync();
        using var response = await Browser.SendAsync(HttpMethod.Get, "/PocketId/admin/scim", null, PluginHost.ApiKey);
        var status = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.True((bool)status["isOn"]!);
        Assert.NotNull(status["lastContactAt"]);
        Assert.Equal("SomeoneWaits", (string?)status["lastFailure"]);
        Assert.NotNull(status["lastFailureAt"]);
        var group = Assert.Single(status["groups"]!.AsArray())!;
        Assert.Equal((PluginHost.GroupId, "Family", true), ((string?)group["id"], (string?)group["displayName"], (bool)group["isConfigured"]!));
    }

    [Fact]
    public async Task Lists_come_in_pages_without_gaps()
    {
        using var pocketId = Host.NewSync();
        for (var i = 0; i < 7; i++)
        {
            pocketId.Add(new SyncUser($"id-{i}", $"user{i}"));
        }

        await pocketId.SyncAsync();
        var ids = new List<string>();
        for (var start = 1; start <= 7; start += 3)
        {
            var page = (await pocketId.SendAsync(HttpMethod.Get, $"Users?startIndex={start}&count=3", null)).Body!;
            Assert.Equal((7, start), ((int)page["totalResults"]!, (int)page["startIndex"]!));
            Assert.Equal("urn:ietf:params:scim:api:messages:2.0:ListResponse", (string?)page["schemas"]![0]);
            var resources = page["Resources"]!.AsArray();
            Assert.Equal(resources.Count, (int)page["itemsPerPage"]!);
            ids.AddRange(resources.Select(r => (string)r!["id"]!));
        }

        Assert.Equal(Enumerable.Range(0, 7).Select(i => $"id-{i}"), ids);
        foreach (var (query, count) in new[] { ("startIndex=0&count=99999", 7), ("startIndex=-5", 7), ("count=0", 0), ("count=-1", 0), ("startIndex=8", 0), ("startIndex=2147483647", 0) })
        {
            var page = (await pocketId.SendAsync(HttpMethod.Get, "Users?" + query, null)).Body!;
            Assert.Equal((7, count), ((int)page["totalResults"]!, page["Resources"]!.AsArray().Count));
        }
    }

    [Theory]
    [InlineData("Users?startIndex=x", "invalidValue")]
    [InlineData("Users?count=1&count=2", "invalidValue")]
    [InlineData("Users?count=99999999999", "invalidValue")]
    [InlineData("Users?filter=userName%20eq%20%22alice%22", "invalidFilter")]
    [InlineData("Groups?filter=x", "invalidFilter")]
    public async Task A_question_that_cannot_be_answered_is_an_error_and_not_a_wrong_list(string path, string type)
    {
        using var pocketId = Host.NewSync();
        AssertError(await pocketId.SendAsync(HttpMethod.Get, path, null), 400, type);
    }

    [Fact]
    public async Task Answers_have_the_statuses_and_headers_of_SCIM()
    {
        using var pocketId = Host.NewSync();
        var user = FakePocketIdSync.UserPayload(Alice).ToJsonString();
        var group = FakePocketIdSync.GroupPayload(PluginHost.GroupId, "Family", ["id-alice"]).ToJsonString();
        foreach (var (type, id, body) in new[] { ("Users", "id-alice", user), ("Groups", PluginHost.GroupId, group) })
        {
            var location = $"{Host.PublicUrl}/PocketId/scim/v2/{type}/{id}";
            using var created = await pocketId.SendRawAsync(HttpMethod.Post, type, body, contentType: "application/scim+json; charset=utf-8");
            Assert.Equal((HttpStatusCode.Created, location), (created.StatusCode, created.Headers.Location!.AbsoluteUri));
            Assert.Equal("application/scim+json", created.Content.Headers.ContentType!.MediaType);
            Assert.True(created.Headers.CacheControl!.NoStore);
            Assert.Equal(id, (string?)JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]);
            // The answer to the first one may have got lost.
            Assert.Equal(HttpStatusCode.OK, (await pocketId.SendAsync(HttpMethod.Post, type, JsonNode.Parse(body))).Status);
            Assert.Equal(HttpStatusCode.OK, (await pocketId.SendAsync(HttpMethod.Get, $"{type}/{id}", null)).Status);
            Assert.Equal(HttpStatusCode.OK, (await pocketId.SendAsync(HttpMethod.Put, $"{type}/{id}", JsonNode.Parse(body))).Status);
            AssertError(await pocketId.SendAsync(HttpMethod.Put, $"{type}/other", JsonNode.Parse(body)), 404, null);
            AssertError(await pocketId.SendAsync(HttpMethod.Get, $"{type}/other", null), 404, null);
            AssertError(await pocketId.SendAsync(HttpMethod.Delete, $"{type}/other", null), 404, null);
            var changed = JsonNode.Parse(body)!;
            changed["externalId"] = "other";
            AssertError(await pocketId.SendAsync(HttpMethod.Put, $"{type}/{id}", changed), 400, "mutability");
        }

        foreach (var path in new[] { $"Groups/{PluginHost.GroupId}", "Users/id-alice" })
        {
            Assert.Equal((HttpStatusCode.NoContent, null), await pocketId.SendAsync(HttpMethod.Delete, path, null));
            AssertError(await pocketId.SendAsync(HttpMethod.Delete, path, null), 404, null);
        }

        Assert.Single(Host.Jellyfin.Users);
    }

    [Fact]
    public async Task Local_accounts_cannot_be_reached_by_any_address()
    {
        var local = Host.Jellyfin.Add("local");
        using var pocketId = Host.NewSync();
        foreach (var id in new[] { local.Id.ToString("N"), local.Id.ToString(), "local", "..%2Flocal", new string('x', 3000) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await pocketId.SendRawAsync(HttpMethod.Get, "Users/" + id, null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await pocketId.SendRawAsync(HttpMethod.Delete, "Users/" + id, null)).StatusCode);
        }

        Assert.Equal(local, Assert.Single(Host.Jellyfin.Users));
    }

    public static TheoryData<string> BadUsers()
    {
        var data = new TheoryData<string>
        {
            string.Empty, "null", "[]", "1", "{", "{}", "\"x\"", "{\"a\":1} x", new string('[', 5000),
            """{"schemas":["S"],"externalId":"id-alice","externalId":"id-bob","userName":"alice","active":true}""",
            """{"schemas":["S"],"externalId":"id-alice","userName":"alice","active":false,"active":true}""",
            """{"schemas":["S"],"externalId":"id-alice","userName":"\ud800","active":true}""",
        };
        foreach (var change in new[]
        {
            "schemas=null", "schemas=[]", "schemas=\"S\"", "schemas=[1]", "schemas=[\"urn:other\"]",
            "externalId=null", "externalId=\"\"", "externalId=1", "externalId=\"a/b\"", "externalId=\"..\"", "externalId=\"a b\"",
            "externalId=\"a\\u0000\"", "externalId=\"" + new string('a', 129) + "\"",
            "userName=null", "userName=\"\"", "userName=1", "userName=[]",
            "active=null", "active=\"true\"", "active=1", "displayName=1", "name=\"x\"", "name={\"givenName\":1}",
            "emails={}", "emails=[1]", "emails=[{}]", "emails=[{\"value\":1}]", "emails=[{\"value\":\"x\",\"primary\":\"yes\"}]",
            "emails=[" + string.Join(',', Enumerable.Repeat("{\"value\":\"x\"}", 11)) + "]",
        })
        {
            var user = FakePocketIdSync.UserPayload(Alice);
            var (name, value) = (change[..change.IndexOf('=', StringComparison.Ordinal)], change[(change.IndexOf('=', StringComparison.Ordinal) + 1)..]);
            user[name] = JsonNode.Parse(value);
            data.Add(user.ToJsonString());
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BadUsers))]
    public async Task A_user_that_breaks_a_rule_is_refused_and_changes_nothing(string body)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        var before = Host.Store.Current;
        foreach (var (method, path) in new[] { (HttpMethod.Post, "Users"), (HttpMethod.Put, "Users/id-alice") })
        {
            using var response = await pocketId.SendRawAsync(method, path, body.Replace("\"S\"", $"\"{Users}\"", StringComparison.Ordinal));
            var error = JsonNode.Parse(await response.Content.ReadAsStringAsync());
            AssertError((response.StatusCode, error), 400, null);
        }

        Assert.Equal(before.Scim.Users.AsEnumerable(), Host.Store.Current.Scim.Users);
        Assert.Equal(before.Links.AsEnumerable(), Host.Store.Current.Links);
        Assert.Equal(ScimProblem.BadRequest, Host.Store.Current.Scim.LastFailure!.Problem);
        Assert.Empty(await pocketId.SyncAsync());
    }

    [Theory]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family"}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":null}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":{}}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":["id-alice"]}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":[{"value":""}]}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":[{"value":"id-alice"},{}]}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":[],"members":[]}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","members":[]}""")]
    [InlineData("""{"schemas":["G"],"displayName":"Family","members":[]}""")]
    [InlineData("""{"externalId":"group-family","displayName":"Family","members":[]}""")]
    [InlineData("""{"schemas":["G"],"externalId":"group-family","displayName":"Family","members":[]""")]
    public async Task A_group_that_breaks_a_rule_takes_access_from_nobody(string body)
    {
        using var pocketId = Host.NewSync();
        pocketId.Add(Alice);
        await pocketId.SyncAsync();
        foreach (var (method, path) in new[] { (HttpMethod.Post, "Groups"), (HttpMethod.Put, "Groups/" + PluginHost.GroupId) })
        {
            using var response = await pocketId.SendRawAsync(method, path, body.Replace("\"G\"", $"\"{Groups}\"", StringComparison.Ordinal));
            AssertError((response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())), 400, null);
        }

        Assert.False(Assert.Single(Host.Jellyfin.Users).IsDisabled);
        Assert.Empty(await pocketId.SyncAsync());
    }

    [Fact]
    public async Task A_member_who_was_never_sent_is_an_error_and_the_others_get_in()
    {
        using var pocketId = Host.NewSync();
        await pocketId.SendAsync(HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(Alice));
        var group = FakePocketIdSync.GroupPayload(PluginHost.GroupId, "Family", ["id-nobody", "id-alice", "id-alice"]);
        AssertError(await pocketId.SendAsync(HttpMethod.Post, "Groups", group), 400, "invalidValue");
        Assert.False(Assert.Single(Host.Jellyfin.Users).IsDisabled);
        var stored = (await pocketId.SendAsync(HttpMethod.Get, "Groups/" + PluginHost.GroupId, null)).Body!;
        Assert.Equal("id-alice", (string?)Assert.Single(stored["members"]!.AsArray())!["value"]);
    }

    [Theory]
    [InlineData("text/plain", 415)]
    [InlineData("application/x-www-form-urlencoded", 415)]
    [InlineData("application/scim+json; charset=utf-16", 415)]
    [InlineData("application/json", 201)]
    [InlineData("APPLICATION/SCIM+JSON; charset=UTF-8", 201)]
    public async Task The_content_type_is_checked(string type, int status)
    {
        using var pocketId = Host.NewSync();
        using var response = await pocketId.SendRawAsync(
            HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(Alice).ToJsonString(), contentType: type);
        Assert.Equal(status, (int)response.StatusCode);
    }

    [Fact]
    public async Task A_body_that_is_too_large_is_refused()
    {
        using var pocketId = Host.NewSync();
        AssertError(
            await pocketId.SendAsync(HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(Alice with { FirstName = new string('a', 20_000) })), 413, null);
        var members = Enumerable.Range(0, 150_000).Select(i => $"id-{i:D20}");
        AssertError(
            await pocketId.SendAsync(HttpMethod.Post, "Groups", FakePocketIdSync.GroupPayload(PluginHost.GroupId, "Family", members)), 413, null);
        Assert.Empty(Host.Store.Current.Scim.Users);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"SchemaVersion":99}""")]
    public async Task Damaged_data_never_looks_like_an_empty_list(string state)
    {
        await using var host = await PluginHost.StartAsync(setUp: false, damagedState: state);
        using var pocketId = new FakePocketIdSync(host, Secrets.New());
        foreach (var path in new[] { "Users", "Groups", "Users/id-alice" })
        {
            AssertError(await pocketId.SendAsync(HttpMethod.Get, path, null), 503, null);
        }

        AssertError(await pocketId.SendAsync(HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(Alice)), 503, null);
        AssertError(await pocketId.SendAsync(HttpMethod.Delete, "Users/id-alice", null), 503, null);
    }

    [Fact]
    public async Task A_disk_that_cannot_be_written_never_looks_like_a_success()
    {
        using var pocketId = Host.NewSync();
        Host.FailWrites();
        var (status, _) = await pocketId.SendAsync(HttpMethod.Post, "Users", FakePocketIdSync.UserPayload(Alice));
        Assert.True((int)status >= 500);
        Host.AllowWrites();
        Assert.Empty(Host.Store.Current.Scim.Users);
    }

    [Fact]
    public async Task Nothing_personal_or_secret_is_logged()
    {
        using var pocketId = Host.NewSync();
        Host.Jellyfin.Add("alice-who-waits");
        pocketId.Add(Alice with { Username = "alice-who-waits", Email = "private@example.com", LastName = "Lastname" });
        pocketId.Add(new SyncUser("id-bob", "bob-the-builder"));
        await pocketId.SyncAsync();
        pocketId.Add(new SyncUser("id-bob", "bob-the-builder") { Disabled = true });
        await pocketId.SyncAsync();
        await pocketId.SendRawAsync(HttpMethod.Post, "Users", "{\"userName\":\"bob-the-builder\"}");
        foreach (var secret in new[] { pocketId.Token, Secrets.Hash(pocketId.Token), "private@example.com", "Lastname", "bob-the-builder", "alice-who-waits", "id-alice" })
        {
            Assert.DoesNotContain(secret, Host.Log.Text, StringComparison.Ordinal);
        }
    }

    private static void AssertError((HttpStatusCode Status, JsonNode? Body) answer, int status, string? type)
    {
        Assert.Equal(status, (int)answer.Status);
        Assert.Equal("urn:ietf:params:scim:api:messages:2.0:Error", (string?)answer.Body!["schemas"]![0]);
        Assert.Equal(status.ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)answer.Body["status"]);
        Assert.NotEmpty((string)answer.Body["detail"]!);
        Assert.True(type is null || type == (string?)answer.Body["scimType"]);
    }

    private async Task<HttpStatusCode> AdminAsync(HttpMethod method, string path)
    {
        using var response = await Browser.SendAsync(method, "/PocketId/admin/" + path, null, PluginHost.ApiKey);
        return response.StatusCode;
    }

    private void FillUsers(int count) => Host.Store.Update(s => s with
    {
        Scim = s.Scim with
        {
            Users = [.. s.Scim.Users, .. Enumerable.Range(0, count - s.Scim.Users.Length).Select(i => new ScimUser
            {
                Person = new PersonKey(Host.Issuer.Issuer, $"id-{i}"),
                Active = true,
                Data = s.Scim.Users[0].Data,
                SeenAt = Host.Clock.GetUtcNow(),
            })],
        },
    });
}
