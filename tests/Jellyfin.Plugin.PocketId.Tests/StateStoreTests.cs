using System.Text.Json;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

public sealed class StateStoreTests : IDisposable
{
    private const string Version4 = """
        {"SchemaVersion":4,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]},"Passwords":{"Mode":"Allow","Selected":[],"Refused":[]},"Pictures":[]}
        """;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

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
                ScimGroupId = "group-1",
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
                    AccessChangedAt = start,
                    DisabledVersion = 7,
                    Closing = true,
                    AdminKeptSince = start,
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
            Scim = new ScimState
            {
                TokenHash = "token-hash",
                TokenCreatedAt = start,
                Users =
                [
                    new ScimUser
                    {
                        Person = person, Active = false, InGroup = true, SeenAt = start,
                        Data = JsonDocument.Parse("""{"userName":"Zoë","more":[1.50,null]}""").RootElement,
                    },
                ],
                Groups = [new ScimGroup { Id = "group-1", DisplayName = "Family", Members = ["person-1"] }],
                LastContactAt = start,
                LastFailure = new ScimFailure(ScimProblem.SomeoneWaits, start),
            },
            Passwords = new PasswordState
            {
                Mode = PasswordMode.RefuseSelected,
                Selected = [user, Guid.NewGuid()],
                Refused = [new RefusedAccount { UserId = user, PreviousProviderId = "provider", HadNoPassword = true }],
            },
            Pictures = [new PluginPicture(user, "picture-hash")],
            Ending = [user, Guid.NewGuid()],
        };
        _folder.OpenStore().Update(_ => state);

        var loaded = _folder.OpenStore().Current;
        Assert.Equal(state.Settings, loaded.Settings);
        Assert.Equal(state.Setups.AsEnumerable(), loaded.Setups);
        Assert.Equal(state.Waiting.AsEnumerable(), loaded.Waiting);
        Assert.Equal(state.Sessions.AsEnumerable(), loaded.Sessions);
        Assert.Equal(state.Links.AsEnumerable(), loaded.Links);
        var user1 = Assert.Single(loaded.Scim.Users);
        Assert.Equal("Zoë", user1.Username);
        Assert.Equal("""{"userName":"Zoë","more":[1.50,null]}""", JsonSerializer.Serialize(user1.Data, Relaxed));
        Assert.Equal(state.Scim.Users[0], user1 with { Data = state.Scim.Users[0].Data });
        var group = Assert.Single(loaded.Scim.Groups);
        Assert.Equal(["person-1"], group.Members.AsEnumerable());
        Assert.Equal(state.Scim.Groups[0], group with { Members = state.Scim.Groups[0].Members });
        Assert.Equal(
            state.Scim, loaded.Scim with { Users = state.Scim.Users, Groups = state.Scim.Groups });
        Assert.Equal(state.Passwords.Mode, loaded.Passwords.Mode);
        Assert.Equal(state.Passwords.Selected.AsEnumerable(), loaded.Passwords.Selected);
        Assert.Equal(state.Passwords.Refused.AsEnumerable(), loaded.Passwords.Refused);
        Assert.Equal(state.Pictures.AsEnumerable(), loaded.Pictures);
        Assert.Equal(state.Ending.AsEnumerable(), loaded.Ending);
    }

    /// <summary>The file as version 4 wrote it before it noted whose sessions still have to end.</summary>
    [Fact]
    public void The_file_of_version_4_without_a_list_of_endings_has_none()
    {
        File.WriteAllText(_folder.StateFile, Version4);
        var store = _folder.OpenStore();
        Assert.Equal(StoreCondition.Ready, store.Condition);
        Assert.False(store.Current.Ending.IsDefault);
        Assert.Empty(store.Current.Ending);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""["22222222-2222-2222-2222-222222222222","22222222-2222-2222-2222-222222222222"]""")]
    public void A_wrong_list_of_endings_is_damaged(string endings)
    {
        File.WriteAllText(_folder.StateFile, Version4[..^1] + $$""","Ending":{{endings}}}""");
        Assert.Equal(StoreCondition.Damaged, _folder.OpenStore().Condition);
    }

    /// <summary>The file as version 3 wrote it, the last one before pictures.</summary>
    [Fact]
    public void The_file_of_version_3_is_taken_over_and_keeps_its_password_setting()
    {
        const string Old = """
            {"SchemaVersion":3,
             "Settings":{"PublicUrl":"https://example.com","IssuerUrl":"https://id.example.com","ClientId":"client",
               "ClientSecret":"secret","GroupName":"family","RecoveryAdminId":"11111111-1111-1111-1111-111111111111","ScimGroupId":"group-1"},
             "Links":[{"Person":{"Issuer":"https://id.example.com","Subject":"person-1"},"UserId":"22222222-2222-2222-2222-222222222222",
               "Username":"alice","LinkedAt":"2026-01-02T03:04:05+00:00","CreatedByPlugin":true,"Access":"Granted",
               "DisabledByPlugin":false,"AccessChangedAt":"2026-01-02T03:04:05+00:00",
               "DisabledVersion":null,"Closing":false,"AdminKeptSince":null}],
             "Setups":[],"Waiting":[],"Sessions":[],
             "Scim":{"TokenHash":"hash","TokenCreatedAt":"2026-01-02T03:04:05+00:00","Users":[],"Groups":[],
               "LastContactAt":null,"LastFailure":null},
             "Passwords":{"Mode":"RefuseEveryone","Selected":[],
               "Refused":[{"UserId":"22222222-2222-2222-2222-222222222222","PreviousProviderId":"provider","HadNoPassword":true}]}}
            """;
        File.WriteAllText(_folder.StateFile, Old);
        var store = _folder.OpenStore();
        Assert.Equal(StoreCondition.Ready, store.Condition);
        Assert.Empty(store.Current.Pictures);
        Assert.Equal(PasswordMode.RefuseEveryone, store.Current.Passwords.Mode);
        var refused = Assert.Single(store.Current.Passwords.Refused);
        Assert.Equal(("provider", true), (refused.PreviousProviderId, refused.HadNoPassword));
        Assert.Equal(("alice", "hash"), (Assert.Single(store.Current.Links).Username, store.Current.Scim.TokenHash));

        store.Update(s => s);
        Assert.Equal(Old, File.ReadAllText(_folder.StateFile + ".bak"));
        Assert.Equal(PasswordMode.RefuseEveryone, _folder.OpenStore().Current.Passwords.Mode);
    }

    /// <summary>The file as version 2 wrote it, the last one before passwords could be refused.</summary>
    [Fact]
    public void The_file_of_version_2_is_taken_over_and_allows_every_password()
    {
        const string Old = """
            {"SchemaVersion":2,
             "Settings":{"PublicUrl":"https://example.com","IssuerUrl":"https://id.example.com","ClientId":"client",
               "ClientSecret":"secret","GroupName":"family","RecoveryAdminId":"11111111-1111-1111-1111-111111111111","ScimGroupId":"group-1"},
             "Links":[{"Person":{"Issuer":"https://id.example.com","Subject":"person-1"},"UserId":"22222222-2222-2222-2222-222222222222",
               "Username":"alice","LinkedAt":"2026-01-02T03:04:05+00:00","CreatedByPlugin":true,"Access":"Removed",
               "DisabledByPlugin":true,"PreviousPasswordProviderId":"provider","AccessChangedAt":"2026-01-02T03:04:05+00:00",
               "DisabledVersion":7,"Closing":true,"AdminKeptSince":null}],
             "Setups":[],"Waiting":[],"Sessions":[],
             "Scim":{"TokenHash":"hash","TokenCreatedAt":"2026-01-02T03:04:05+00:00",
               "Users":[{"Person":{"Issuer":"https://id.example.com","Subject":"person-1"},"Data":{"userName":"alice"},"Active":true,
                 "InGroup":false,"SeenAt":"2026-01-02T03:04:05+00:00"}],
               "Groups":[{"Id":"group-1","DisplayName":"Family","Members":[]}],"LastContactAt":null,"LastFailure":null}}
            """;
        File.WriteAllText(_folder.StateFile, Old);
        var store = _folder.OpenStore();
        Assert.Equal(StoreCondition.Ready, store.Condition);
        Assert.Equal(PasswordMode.Allow, store.Current.Passwords.Mode);
        Assert.Empty(store.Current.Passwords.Refused);
        Assert.Empty(store.Current.Pictures);
        var link = Assert.Single(store.Current.Links);
        Assert.Equal((AccessState.Removed, true, 7u, true), (link.Access, link.DisabledByPlugin, link.DisabledVersion!.Value, link.Closing));
        Assert.Equal(("hash", "alice", "Family"), (store.Current.Scim.TokenHash, store.Current.Scim.Users[0].Username, store.Current.Scim.Groups[0].DisplayName));

        store.Update(s => s);
        Assert.Equal(Old, File.ReadAllText(_folder.StateFile + ".bak"));
        Assert.Equal(PocketIdState.CurrentSchemaVersion, _folder.OpenStore().Current.SchemaVersion);
    }

    /// <summary>The file as version 1 of the plugin wrote it.</summary>
    [Fact]
    public void The_file_of_an_older_version_is_taken_over_and_kept_as_the_backup()
    {
        const string Old = """
            {"SchemaVersion":1,
             "Settings":{"PublicUrl":"https://example.com","IssuerUrl":"https://id.example.com","ClientId":"client",
               "ClientSecret":"secret","GroupName":"family","RecoveryAdminId":"11111111-1111-1111-1111-111111111111"},
             "Links":[{"Person":{"Issuer":"https://id.example.com","Subject":"person-1"},"UserId":"22222222-2222-2222-2222-222222222222",
               "Username":"alice","LinkedAt":"2026-01-02T03:04:05+00:00","CreatedByPlugin":true,"Access":"Granted",
               "DisabledByPlugin":false,"PreviousPasswordProviderId":"provider","ScimUser":null}],
             "Setups":[],
             "Waiting":[{"Person":{"Issuer":"https://id.example.com","Subject":"person-2"},"Username":"bob","Reason":"UsernameTaken",
               "Since":"2026-01-02T03:04:05+00:00"}],
             "Sessions":[{"Person":{"Issuer":"https://id.example.com","Subject":"person-1"},"PocketIdSessionId":"sid",
               "UserId":"22222222-2222-2222-2222-222222222222","DeviceId":"device","TokenHash":"hash","StartedAt":"2026-01-02T03:04:05+00:00"}]}
            """;
        File.WriteAllText(_folder.StateFile, Old);
        var store = _folder.OpenStore();
        Assert.Equal(StoreCondition.Ready, store.Condition);
        Assert.Equal(Old, File.ReadAllText(_folder.StateFile));
        Assert.Equal("family", store.Current.Settings!.GroupName);
        Assert.Null(store.Current.Settings.ScimGroupId);
        Assert.Equal(("alice", AccessState.Granted, false), (store.Current.Links[0].Username, store.Current.Links[0].Access, store.Current.Links[0].Closing));
        Assert.Equal("bob", Assert.Single(store.Current.Waiting).Username);
        Assert.Equal("sid", Assert.Single(store.Current.Sessions).PocketIdSessionId);
        Assert.Null(store.Current.Scim.TokenHash);
        Assert.Empty(store.Current.Pictures);

        store.Update(s => s);
        Assert.Equal(Old, File.ReadAllText(_folder.StateFile + ".bak"));
        Assert.Equal("alice", Assert.Single(_folder.OpenStore().Current.Links).Username);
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
    [InlineData("""{"SchemaVersion":1,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":null}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":2,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[]}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":2,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":null}}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":3,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]}}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":3,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]},"Passwords":{"Mode":"Allow","Selected":[],"Refused":null}}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":3,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]},"Passwords":{"Mode":"RefuseEveryone","Selected":[],"Refused":[]}}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":4,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]},"Passwords":{"Mode":"Allow","Selected":[],"Refused":[]}}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":4,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]},"Passwords":{"Mode":"Allow","Selected":[],"Refused":[]},"Pictures":null}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":4,"Settings":null,"Links":[],"Setups":[],"Waiting":[],"Sessions":[],"Scim":{"Users":[],"Groups":[]},"Passwords":{"Mode":"Allow","Selected":[],"Refused":[]},"Pictures":[{"UserId":"22222222-2222-2222-2222-222222222222","Hash":"a"},{"UserId":"22222222-2222-2222-2222-222222222222","Hash":"a"}]}""", StoreCondition.Damaged)]
    [InlineData("""{"SchemaVersion":5,"SomethingNew":true}""", StoreCondition.NewerVersion)]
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
        store.Update(s => s.WithSetup(Setup("one")));
        store.Update(s => s.WithSetup(Setup("two")));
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
    public void Nothing_is_written_when_nothing_changes()
    {
        var store = _folder.OpenStore();
        store.Update(s => s.WithSetup(Setup("one")));
        store.Update(s => s.WithSetup(Setup("two")));
        var files = new[] { _folder.StateFile, _folder.StateFile + ".bak" };
        var before = files.Select(f => (File.ReadAllText(f), File.GetLastWriteTimeUtc(f))).ToList();
        store.Update(s => s);
        // A new object with the same content.
        store.Update(s => s with { Setups = [.. s.Setups] });
        Assert.Equal(before, files.Select(f => (File.ReadAllText(f), File.GetLastWriteTimeUtc(f))));
        Assert.Equal("one", Assert.Single(System.Text.Json.Nodes.JsonNode.Parse(before[1].Item1)!["Setups"]!.AsArray())!["SetupName"]!.GetValue<string>());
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

    [Theory]
    [InlineData("folder")]
    [InlineData("folder and file")]
    [InlineData("only the backup")]
    [InlineData("file is a link to nothing")]
    [InlineData("backup is a link to nothing")]
    [InlineData("folder is a link to nothing")]
    [InlineData("file is a folder")]
    public void What_cannot_be_read_is_never_taken_for_the_first_start(string problem)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var (folder, away) = (Path.Combine(_folder.Path, "pocketid"), Path.Combine(_folder.Path, "away"));
        var (file, backup) = (Path.Combine(folder, "state.json"), Path.Combine(folder, "state.json.bak"));
        var written = Open(folder);
        written.Update(s => s.WithSetup(Setup("one")));
        written.Update(s => s.WithSetup(Setup("two")));
        var (content, old) = (File.ReadAllText(file), File.ReadAllText(backup));
        switch (problem)
        {
            case "folder":
                File.SetUnixFileMode(folder, UnixFileMode.None);
                break;
            case "folder and file":
                File.SetUnixFileMode(file, UnixFileMode.None);
                File.SetUnixFileMode(folder, UnixFileMode.None);
                break;
            case "only the backup":
                File.Move(file, away);
                File.SetUnixFileMode(backup, UnixFileMode.None);
                break;
            case "file is a link to nothing":
                File.Move(file, away);
                File.Delete(backup);
                File.CreateSymbolicLink(file, away + "-gone");
                break;
            case "backup is a link to nothing":
                File.Move(file, away);
                File.Delete(backup);
                File.CreateSymbolicLink(backup, away + "-gone");
                break;
            case "folder is a link to nothing":
                Directory.Move(folder, away);
                Directory.CreateSymbolicLink(folder, away + "-gone");
                break;
            default:
                File.Move(file, away);
                File.Delete(backup);
                Directory.CreateDirectory(file);
                break;
        }

        var store = Open(folder);
        Assert.Equal(StoreCondition.Unreadable, store.Condition);
        Assert.Throws<StoreUnavailableException>(() => store.Update(s => s.WithSetup(Setup("three"))));

        // Everything is as it was, and works again when the reason is gone.
        switch (problem)
        {
            case "folder is a link to nothing":
                File.Delete(folder);
                Directory.Move(away, folder);
                break;
            case "folder":
            case "folder and file":
                File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                break;
            case "only the backup":
                File.SetUnixFileMode(backup, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(away, file);
                break;
            default:
                return;
        }

        Assert.Equal((content, old), (File.ReadAllText(file), File.ReadAllText(backup)));
        Assert.Equal("two", Assert.Single(Open(folder).Current.Setups).SetupName);
    }

    [Theory]
    [InlineData("the file appears")]
    [InlineData("only the backup appears")]
    [InlineData("another file")]
    [InlineData("the file is gone")]
    [InlineData("the folder is gone")]
    public void A_file_that_changes_while_Jellyfin_runs_is_not_overwritten(string change)
    {
        var (folder, away) = (Path.Combine(_folder.Path, "pocketid"), Path.Combine(_folder.Path, "away"));
        var (file, backup) = (Path.Combine(folder, "state.json"), Path.Combine(folder, "state.json.bak"));
        var appears = change.EndsWith("appears", StringComparison.Ordinal);
        var store = Open(folder);
        if (!appears)
        {
            store.Update(s => s.WithSetup(Setup("one")));
            store.Update(s => s.WithSetup(Setup("two")));
        }

        // As when a disk is mounted late, or lost, or somebody restores a copy.
        var other = Open(away);
        other.Update(s => s.WithSetup(Setup("other")));
        other.Update(s => s.WithSetup(Setup("another")));
        if (change == "the folder is gone")
        {
            Directory.Delete(folder, recursive: true);
        }
        else if (change == "the file is gone")
        {
            File.Delete(file);
        }
        else
        {
            Directory.CreateDirectory(folder);
            var name = change == "only the backup appears" ? "state.json.bak" : "state.json";
            File.Copy(Path.Combine(away, name), Path.Combine(folder, name), overwrite: true);
        }

        var before = Files();
        Assert.Equal(StoreCondition.Ready, store.Condition);
        Assert.Throws<StoreUnavailableException>(() => store.Update(s => s.WithSetup(Setup("three"))));
        Assert.Equal(StoreCondition.ChangedOutside, store.Condition);
        Assert.Throws<StoreUnavailableException>(() => store.Current);
        Assert.Throws<StoreUnavailableException>(() => store.Update(s => s.WithSetup(Setup("three"))));
        Assert.Equal(before, Files());

        string Files() => !Directory.Exists(folder) ? "none" : string.Join('\n', new[] { file, backup }.Select(f => File.Exists(f) ? File.ReadAllText(f) : "none"));
    }

    [Fact]
    public void A_folder_that_becomes_unreadable_while_Jellyfin_runs_fails_the_change_and_is_used_again_later()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Path.Combine(_folder.Path, "pocketid");
        var store = Open(folder);
        store.Update(s => s.WithSetup(Setup("one")));
        File.SetUnixFileMode(folder, UnixFileMode.None);
        Assert.ThrowsAny<Exception>(() => store.Update(s => s.WithSetup(Setup("two"))));
        Assert.Equal("one", Assert.Single(store.Current.Setups).SetupName);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        store.Update(s => s.WithSetup(Setup("two")));
        Assert.Equal("two", Assert.Single(Open(folder).Current.Setups).SetupName);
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
        store.Update(s => s.WithSetup(Setup("one")));
        store.Update(s => s.WithSetup(Setup("two")));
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
    public void Rules_about_passwords_are_kept()
    {
        var store = _folder.OpenStore();
        var recovery = Guid.NewGuid();
        var refuse = PasswordState.Empty with { Mode = PasswordMode.RefuseEveryone };
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s with { Passwords = refuse }));
        store.Update(s => s with
        {
            Passwords = refuse,
            Settings = new PocketIdSettings
            {
                PublicUrl = "https://example.com", IssuerUrl = "https://id.example.com", ClientId = "client", ClientSecret = "secret",
                GroupName = "family", RecoveryAdminId = recovery,
            },
        });
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s.WithRefused(Refused(recovery))));
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s.WithLink(Link("one", recovery))));
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s with { Settings = s.Settings! with { RecoveryAdminId = null } }));
        var other = Refused(Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => store.Update(s => s with { Passwords = refuse with { Refused = [other, other] } }));
        Assert.Empty(store.Current.Passwords.Refused);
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

    private static StateStore Open(string folder) => new(folder, Microsoft.Extensions.Logging.Abstractions.NullLogger<StateStore>.Instance);

    private static AccountSetup Setup(string name, string person = "person") =>
        new() { Person = new PersonKey("https://id.example.com", person), SetupName = name };

    private static RefusedAccount Refused(Guid user) => new() { UserId = user, PreviousProviderId = "provider", HadNoPassword = false };

    private static AccountLink Link(string person, Guid user) =>
        new() { Person = new PersonKey("https://id.example.com", person), UserId = user, LinkedAt = DateTimeOffset.UnixEpoch };
}
