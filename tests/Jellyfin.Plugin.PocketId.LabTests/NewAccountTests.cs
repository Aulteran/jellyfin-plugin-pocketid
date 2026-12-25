using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Jellyfin.Plugin.PocketId.LabTests;

/// <summary>What others can see of an account, and do with it, while the plugin creates it in the real Jellyfin.</summary>
[Trait("Lab", "NewAccounts")]
public class NewAccountTests(ITestOutputHelper output) : ScimTest(output)
{
    private const string Prefix = "pocketid-setup-";
    private const int People = 8;
    private const int Seen = 3;

    private readonly ConcurrentDictionary<string, string> _seen = new();
    private readonly ConcurrentQueue<string> _openings = new();
    private readonly ConcurrentQueue<string> _tokens = new();
    private int _tries;

    [Theory]
    [InlineData("sign-in")]
    [InlineData("sync")]
    public async Task A_new_account_is_closed_to_everyone_until_it_is_ready(string way)
    {
        var people = new List<(string Id, string Name)>();

        // Anybody who is signed in to Jellyfin can list its users.
        var viewer = Lab.JellyfinUser("viewer");
        var token = (await PasswordAsync(viewer.Name, viewer.Password)).Token!;
        using var stop = new CancellationTokenSource();
        var watchers = Enumerable.Range(0, 8).Select(_ => Task.Run(() => WatchAsync(token, stop.Token))).ToList();
        try
        {
            // An account is there for some milliseconds only, so a busy computer can miss all of a few.
            while (people.Count < People || (_seen.Count < Seen && people.Count < 10 * People))
            {
                var next = new List<(string Id, string Name)>();
                for (var i = 0; i < People; i++)
                {
                    next.Add(await CreatePersonAsync());
                }

                people.AddRange(next);
                if (way == "sync")
                {
                    await SyncTwiceAsync();
                    continue;
                }

                foreach (var person in next)
                {
                    using var browser = await OpenBrowserAsync(person.Id);
                    await browser.SignInAsync();
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(watchers).WaitAsync(TimeSpan.FromSeconds(30));
        }

        // Otherwise nothing below means anything.
        Assert.True(_seen.Count >= Seen, $"Only {_seen.Count} of {people.Count} accounts were seen while they were created.");
        Assert.Empty(_openings);
        foreach (var early in _tokens)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(early));
        }

        Assert.Empty(_tokens);
        foreach (var person in people)
        {
            var user = (await FindUserAsync(person.Name))!;
            Assert.False((bool)user["Policy"]!["IsDisabled"]!);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PasswordAsync(person.Name, string.Empty)).Status);
        }

        Evidence($"{way}: {_seen.Count} of {people.Count} new accounts seen under their temporary name, always disabled; "
            + $"{_tries} tries to sign in with an empty password or to reset it, all refused");
    }

    [Fact]
    public async Task A_new_account_has_the_same_settings_as_one_that_Jellyfin_creates()
    {
        var made = await CreateJellyfinUserAsync(await Lab.JellyfinAdminTokenAsync(), null);
        var person = await CreatePersonAsync();
        using var browser = await OpenBrowserAsync(person.Id);
        var (id, _) = await browser.SignInAsync();
        var (expected, actual) = (await GetUserAsync(made.Id), await GetUserAsync(id));
        foreach (var part in new[] { "Policy", "Configuration" })
        {
            Assert.Equal(expected[part]!.ToJsonString(), actual[part]!.ToJsonString());
        }

        var entries = await Lab.JellyfinAsync(HttpMethod.Get, "/System/ActivityLog/Entries?limit=50", null, await Lab.JellyfinAdminTokenAsync());
        Assert.Contains(entries!["Items"]!.AsArray(), e => Text(e!["Type"]) == "UserCreated" && Text(e["Name"]).Contains(Prefix, StringComparison.Ordinal));
        Evidence("policy and configuration equal those of an account from POST /Users/New; Jellyfin's activity log has the new user");
    }

    private async Task WatchAsync(string token, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var users = (await Lab.JellyfinAsync(HttpMethod.Get, "/Users", null, token))!.AsArray();
            foreach (var user in users.Where(u => Text(u!["Name"]).StartsWith(Prefix, StringComparison.Ordinal)))
            {
                var (name, id) = (Text(user!["Name"]), Text(user["Id"]));
                _seen.TryAdd(name, id);
                if (!(bool)user["Policy"]!["IsDisabled"]!)
                {
                    _openings.Enqueue("enabled");
                }

                Interlocked.Add(ref _tries, 3);
                var (status, session) = await PasswordAsync(name, string.Empty);
                if (session is not null)
                {
                    _tokens.Enqueue(session);
                }

                Record(status, "by name");

                // The ID stays when the account gets its real name, so this may also be an ordinary wrong password.
                if (await StatusAsync(HttpMethod.Post, $"/Users/{id}/Authenticate?pw=wrong", null, null) == HttpStatusCode.OK)
                {
                    _openings.Enqueue("by ID");
                }

                Record(await StatusAsync(HttpMethod.Post, "/Users/ForgotPassword", new JsonObject { ["EnteredUsername"] = name }, null), "reset");
            }
        }
    }

    private void Record(HttpStatusCode status, string way)
    {
        if (status != HttpStatusCode.Forbidden)
        {
            _openings.Enqueue($"{way}: {status}");
        }
    }
}
