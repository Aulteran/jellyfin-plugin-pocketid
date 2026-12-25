using System.Text.Json;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

public sealed class StateStoreTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Everything_survives_a_restart()
    {
        var person = new PersonKey("https://id.example.com", "person-1");
        var user = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var state = PocketIdState.Empty with
        {
            Settings = new PocketIdSettings
            {
                PublicUrl = "https://example.com/jellyfin",
                IssuerUrl = person.Issuer,
                ClientId = "client",
                ClientSecret = "secret",
                GroupName = "Größe & Co",
                RecoveryAdminId = Guid.NewGuid(),
            },
            Links =
            [
                new AccountLink
                {
                    Person = person,
                    UserId = user,
                    Username = "example",
                    LinkedAt = start,
                    CreatedByPlugin = true,
                    Access = AccessState.Disabled,
                    DisabledByPlugin = true,
                    PreviousPasswordProviderId = "provider",
                    ScimUser = JsonDocument.Parse("""{"active":false}""").RootElement,
                },
            ],
            Setups = [new AccountSetup { Person = person, SetupName = "setup", UserId = user }],
            Waiting = [new WaitingAccount { Person = person, Username = null, Reason = WaitingReason.UsernameNotAllowed, Since = start }],
            Sessions =
            [
                new LinkedSession
                {
                    Person = person, PocketIdSessionId = "sid", UserId = user, DeviceId = "device", TokenHash = "hash", StartedAt = start,
                },
            ],
        };
        _folder.OpenStore().Update(_ => state);

        var loaded = _folder.OpenStore().Current;
        Assert.Equal(state.Settings, loaded.Settings);
        Assert.Equal(state.Setups.AsEnumerable(), loaded.Setups);
        Assert.Equal(state.Waiting.AsEnumerable(), loaded.Waiting);
        Assert.Equal(state.Sessions.AsEnumerable(), loaded.Sessions);
        var link = Assert.Single(loaded.Links);
        Assert.Equal(state.Links[0] with { ScimUser = null }, link with { ScimUser = null });
        Assert.False(link.ScimUser!.Value.GetProperty("active").GetBoolean());
    }

    [Fact]
    public void The_first_start_is_empty() => Assert.Empty(_folder.OpenStore().Current.Links);

    [Theory]
    [InlineData("", StoreCondition.Damaged)]
    [InlineData("{", StoreCondition.Damaged)]
    [InlineData("null", StoreCondition.Damaged)]
    [InlineData("[]", StoreCondition.Damaged)]
    [InlineData("{}", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":1}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":0,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[]}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":1,"Settings":null,"Links":null,"Setups":[],"Waiting":[],"Sessions":[]}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":1,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"New":1}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":2,"SomethingNew":true}""", StoreCondition.NewerVersion)]
    public void A_file_that_cannot_be_trusted_stops_everything_and_stays_as_it_is(string content, StoreCondition condition)
    {
        File.WriteAllText(_folder.StateFile, content);
        var store = _folder.OpenStore();
        Assert.Equal(condition, store.Condition);
        Assert.Throws<StoreUnavailableException>(() => store.Current);
        Assert.Throws<StoreUnavailableException>(() => store.Update(s => s));
        Assert.Equal(content, File.ReadAllText(_folder.StateFile));
    }

    [Fact]
    public void A_lost_file_is_noticed_by_its_backup()
    {
        var store = _folder.OpenStore();
        store.Update(s => s);
        store.Update(s => s);
        File.Delete(_folder.StateFile);
        Assert.Equal(StoreCondition.Damaged, _folder.OpenStore().Condition);
    }

    [Fact]
    public void The_backup_is_the_state_before_the_last_change()
    {
        var store = _folder.OpenStore();
        store.Update(s => s.WithSetup(Setup("one")));
        store.Update(s => s.WithSetup(Setup("two")));
        File.Copy(_folder.StateFile + ".bak", _folder.StateFile, overwrite: true);
        Assert.Equal("one", Assert.Single(_folder.OpenStore().Current.Setups).SetupName);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_an_empty_one()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        _folder.OpenStore().Update(s => s);
        File.SetUnixFileMode(_folder.StateFile, UnixFileMode.None);
        Assert.Equal(StoreCondition.Unreadable, _folder.OpenStore().Condition);
    }

    [Fact]
    public void Only_the_owner_can_read_the_files()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var inner = Path.Combine(_folder.Path, "pocketid");
        var store = new StateStore(inner, Microsoft.Extensions.Logging.Abstractions.NullLogger<StateStore>.Instance);
        store.Update(s => s);
        store.Update(s => s);
        const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(Private | UnixFileMode.UserExecute, File.GetUnixFileMode(inner));
        Assert.Equal(2, Directory.GetFiles(inner).Length);
        foreach (var file in Directory.GetFiles(inner))
        {
            Assert.Equal(Private, File.GetUnixFileMode(file));
        }
    }

    [Fact]
    public void A_failed_write_changes_nothing()
    {
        var store = _folder.OpenStore();
        store.Update(s => s.WithSetup(Setup("one")));
        _folder.FailWrites();
        Assert.ThrowsAny<Exception>(() => store.Update(s => s.WithSetup(Setup("two"))));
        Assert.Equal("one", Assert.Single(store.Current.Setups).SetupName);
        _folder.AllowWrites();
        Assert.Equal("one", Assert.Single(_folder.OpenStore().Current.Setups).SetupName);
    }

    [Fact]
    public void Rules_across_links_are_kept()
    {
        var store = _folder.OpenStore();
        var user = Guid.NewGuid();
        store.Update(s => s.WithLink(Link("one", user)));
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s.WithLink(Link("two", user))));
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s with { Links = s.Links.Add(Link("one", Guid.NewGuid())) }));
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s.WithLink(Link(" ", Guid.NewGuid()))));
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s.WithLink(Link("two", Guid.Empty))));
        Assert.Equal(user, Assert.Single(store.Current.Links).UserId);
    }

    [Fact]
    public void A_file_with_one_user_linked_twice_is_damaged()
    {
        var user = Guid.NewGuid();
        var state = PocketIdState.Empty with { Links = [Link("one", user), Link("two", user)] };
        File.WriteAllText(_folder.StateFile, JsonSerializer.Serialize(state));
        Assert.Equal(StoreCondition.Damaged, _folder.OpenStore().Condition);
    }

    [Fact]
    public void Simultaneous_changes_are_all_kept()
    {
        var store = _folder.OpenStore();
        Parallel.For(0, 50, i => store.Update(s => s.WithSetup(Setup($"setup-{i}", $"person-{i}"))));
        Assert.Equal(50, _folder.OpenStore().Current.Setups.Length);
    }

    private static AccountSetup Setup(string name, string person = "person") =>
        new() { Person = new PersonKey("https://id.example.com", person), SetupName = name };

    private static AccountLink Link(string person, Guid user) =>
        new() { Person = new PersonKey("https://id.example.com", person), UserId = user, LinkedAt = DateTimeOffset.UnixEpoch };
}
