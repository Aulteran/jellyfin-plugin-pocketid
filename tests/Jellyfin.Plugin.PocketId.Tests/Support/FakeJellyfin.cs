using System.Collections.Concurrent;
using System.Net;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Passwords;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>
/// Jellyfin's behaviour where it matters to the plugin: names are compared without regard to case, a clash throws, and
/// a disabled account keeps its sessions. The lab tests check the real one.
/// </summary>
internal sealed class FakeJellyfin : IJellyfinServer
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, JellyfinUser> _users = [];
    private readonly Dictionary<Guid, uint> _versions = [];
    private readonly Dictionary<string, Guid> _tokens = [];
    private readonly ConcurrentDictionary<Guid, string> _pictures = new();
    private readonly Dictionary<Guid, int> _wrongPasswords = [];

    /// <summary>Gets or sets what runs before a change, named by the method. It may throw, as a crash would.</summary>
    public Action<string>? Before { get; set; }

    /// <summary>Gets or sets what runs after a change.</summary>
    public Action<string>? After { get; set; }

    /// <summary>Gets or sets the answer of the remote access and schedule checks.</summary>
    public SignInRefusal? Refusal { get; set; }

    /// <summary>Gets or sets what else can keep every user from signing in.</summary>
    public SignInLimits Limits { get; set; } = new(null, true, false, true);

    /// <summary>Gets or sets after how many wrong passwords Jellyfin disables an account.</summary>
    public int? WrongPasswordLimit { get; set; }

    /// <summary>Gets the authentication providers of other plugins. They know the same passwords and leave none in Jellyfin.</summary>
    public HashSet<string> OtherProviders { get; } = [];

    /// <summary>Gets or sets what happens after a password was checked and before the answer is there.</summary>
    public Func<Task>? WhileChecking { get; set; }

    /// <summary>Gets how many passwords were checked.</summary>
    public int PasswordChecks { get; private set; }

    /// <summary>Gets or sets whether Jellyfin itself refuses to start sessions.</summary>
    public bool TooManySessions { get; set; }

    public List<ClientDevice> Devices { get; } = [];

    public Version Version { get; set; } = new(12, 0, 0);

    public string? LoginText { get; set; }

    public string? CustomCss { get; set; }

    public int TokenCount
    {
        get
        {
            lock (_lock)
            {
                return _tokens.Count;
            }
        }
    }

    public IReadOnlyList<JellyfinUser> Users
    {
        get
        {
            lock (_lock)
            {
                return [.. _users.Values];
            }
        }
    }

    public SignInLimits? GetSignInLimits(Guid id) => Find(id) is null ? null : Limits;

    public JellyfinUser Add(string name, bool admin = false, bool disabled = false, bool password = true)
    {
        var user = new JellyfinUser(Guid.NewGuid(), name, admin, disabled, password, RefusingAuthenticationProvider.JellyfinId);
        lock (_lock)
        {
            _users.Add(user.Id, user);
            _versions.Add(user.Id, 0);
        }

        return user;
    }

    public void Delete(Guid id)
    {
        lock (_lock)
        {
            _users.Remove(id);
        }
    }

    /// <summary>Changes a user as an administrator does on Jellyfin's pages, which always counts as a change.</summary>
    public void Change(Guid id, Func<JellyfinUser, JellyfinUser> change)
    {
        lock (_lock)
        {
            _users[id] = change(_users[id]);
            _versions[id]++;
        }
    }

    public uint GetDisabledVersion(Guid id)
    {
        lock (_lock)
        {
            return _versions[id];
        }
    }

    public static string PasswordOf(string name) => $"the-password-of-{name}";

    /// <summary>Says how many wrong passwords there were since the last right one.</summary>
    public int WrongPasswordsOf(Guid id)
    {
        lock (_lock)
        {
            return _wrongPasswords.GetValueOrDefault(id);
        }
    }

    public bool HasPasswordProvider(string id) =>
        id is RefusingAuthenticationProvider.JellyfinId or RefusingAuthenticationProvider.Id || OtherProviders.Contains(id);

    /// <summary>As Jellyfin's UserManager: it checks the password first and the account only after a right one.</summary>
    public async Task<bool> CheckPasswordAsync(Guid id, string password, ClientDevice device)
    {
        var (isRight, refusal) = Check(id, password, device);
        await (WhileChecking?.Invoke() ?? Task.CompletedTask);
        return refusal is { } reason ? throw new SignInRefusedException(reason) : isRight;
    }

    private (bool IsRight, SignInRefusal? Refusal) Check(Guid id, string password, ClientDevice device)
    {
        lock (_lock)
        {
            PasswordChecks++;
            var user = _users[id];
            var isRight = OtherProviders.Contains(user.PasswordProviderId) ? password == PasswordOf(user.Name)
                : user.PasswordProviderId is "" or RefusingAuthenticationProvider.JellyfinId
                    && password == (user.HasPassword ? PasswordOf(user.Name) : string.Empty);
            if (!isRight)
            {
                var count = _wrongPasswords[id] = _wrongPasswords.GetValueOrDefault(id) + 1;
                _users[id] = count >= WrongPasswordLimit ? user with { IsDisabled = true } : user;
                return (false, null);
            }

            _wrongPasswords[id] = user.IsDisabled ? _wrongPasswords.GetValueOrDefault(id) : 0;
        }

        return (true, CheckSignIn(id, device.Address));
    }

    public IReadOnlyList<string> GetSessions(Guid userId)
    {
        lock (_lock)
        {
            return [.. _tokens.Where(t => t.Value == userId).Select(t => Secrets.Hash(t.Key))];
        }
    }

    public bool HasSessions(Guid userId)
    {
        lock (_lock)
        {
            return _tokens.ContainsValue(userId);
        }
    }

    public Task EndAllSessionsAsync(Guid userId) => ChangeAsync(nameof(EndAllSessionsAsync), () =>
    {
        lock (_lock)
        {
            foreach (var token in _tokens.Where(t => t.Value == userId).ToList())
            {
                _tokens.Remove(token.Key);
            }
        }
    });

    public string NewToken(Guid id)
    {
        var token = Secrets.New();
        lock (_lock)
        {
            _tokens.Add(token, id);
        }

        return token;
    }

    /// <summary>Brings back an ended session, as Jellyfin can when a request of it is under way.</summary>
    public void Restore(string token, Guid userId)
    {
        lock (_lock)
        {
            _tokens.Add(token, userId);
        }
    }

    public Guid? UserOfToken(string token)
    {
        lock (_lock)
        {
            return _tokens.TryGetValue(token, out var id) ? id : null;
        }
    }

    public string PictureFolder { get; set; } = string.Empty;

    public string? GetPicture(Guid userId) => _pictures.GetValueOrDefault(userId);

    public Task SetPictureAsync(Guid userId, string? old, string path) => ChangeAsync(nameof(SetPictureAsync), () =>
    {
        if (GetPicture(userId) == old)
        {
            _pictures[userId] = path;
        }
    });

    /// <summary>Uploads a picture as a person does in Jellyfin. The file of the old one stays.</summary>
    public string UploadPicture(Guid userId, byte[] content)
    {
        var path = Path.Combine(PictureFolder, Find(userId)!.Name, "profile.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return _pictures[userId] = path;
    }

    /// <summary>Deletes a picture as a person does in Jellyfin.</summary>
    public void DeletePicture(Guid userId)
    {
        if (_pictures.TryRemove(userId, out var path))
        {
            File.Delete(path);
        }
    }

    /// <summary>Saves an old copy of the user, which knows another picture or none.</summary>
    public void ForgetPicture(Guid userId, string? old)
    {
        _pictures.TryRemove(userId, out _);
        if (old is not null)
        {
            _pictures[userId] = old;
        }
    }

    public IReadOnlyList<JellyfinUser> GetUsers() => Users;

    public Version GetVersion() => Version;

    public (string? Text, string? Css) GetLoginBranding() => (LoginText, CustomCss);

    public void SetLoginBranding(string? text, string? css)
    {
        LoginText = text;
        CustomCss = css;
    }

    /// <summary>Does not count as a change of the "disabled" setting, as in the real one.</summary>
    public Task SetPasswordProviderAsync(Guid id, string providerId, bool needsPassword) =>
        ChangeAsync($"{nameof(SetPasswordProviderAsync)} {Find(id)?.Name}", () => Set(
            id, u => u with { PasswordProviderId = providerId, HasPassword = u.HasPassword || needsPassword }));

    /// <summary>Changes a user in a way the plugin cannot see in <see cref="GetDisabledVersion"/>.</summary>
    public void Set(Guid id, Func<JellyfinUser, JellyfinUser> change)
    {
        lock (_lock)
        {
            _users[id] = change(_users[id]);
        }
    }

    public JellyfinUser? Find(Guid id)
    {
        lock (_lock)
        {
            return _users.GetValueOrDefault(id);
        }
    }

    public JellyfinUser? FindByName(string name) =>
        Users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));

    public async Task<Guid> CreateAsync(string name)
    {
        var id = Guid.Empty;
        await ChangeAsync(nameof(CreateAsync), () =>
        {
            ThrowIfTaken(name);
            id = Add(name, disabled: true).Id;
        });
        return id;
    }

    public Task SecureNewAccountAsync(Guid id) => ChangeAsync(
        nameof(SecureNewAccountAsync),
        () => Change(id, u => u with { IsDisabled = true, IsAdministrator = false, HasPassword = true }));

    public Task RenameAsync(JellyfinUser user, string name) => ChangeAsync(nameof(RenameAsync), () =>
    {
        ThrowIfTaken(name);
        Change(user.Id, u => u with { Name = name });
    });

    public async Task<uint?> SetDisabledAsync(Guid id, bool disabled)
    {
        uint? version = null;
        await ChangeAsync(nameof(SetDisabledAsync), () =>
        {
            if (Find(id)!.IsDisabled != disabled)
            {
                Change(id, u => u with { IsDisabled = disabled });
                version = GetDisabledVersion(id);
            }
        });
        return version;
    }

    public SignInRefusal? CheckSignIn(Guid id, IPAddress address) =>
        Find(id) is null or { IsDisabled: true } ? SignInRefusal.AccountDisabled : Refusal;

    public Task<NewSession> StartSessionAsync(Guid id, ClientDevice device)
    {
        if (TooManySessions)
        {
            throw new SignInRefusedException(SignInRefusal.SessionNotAllowed);
        }

        Devices.Add(device);
        var session = new NewSession("fake-server", NewToken(id));
        After?.Invoke(nameof(StartSessionAsync));
        return Task.FromResult(session);
    }

    public bool SessionExists(Guid userId, string tokenHash)
    {
        lock (_lock)
        {
            return _tokens.Any(t => t.Value == userId && Secrets.Hash(t.Key) == tokenHash);
        }
    }

    public Task EndSessionAsync(Guid userId, string tokenHash)
    {
        Before?.Invoke(nameof(EndSessionAsync));
        lock (_lock)
        {
            foreach (var token in _tokens.Where(t => t.Value == userId && Secrets.Hash(t.Key) == tokenHash).ToList())
            {
                _tokens.Remove(token.Key);
            }
        }

        return Task.CompletedTask;
    }

    private void ThrowIfTaken(string name)
    {
        if (FindByName(name) is not null)
        {
            throw new ArgumentException("A user with that name already exists.");
        }
    }

    private async Task ChangeAsync(string step, Action change)
    {
        // Lets another request in, so that a missing lock would show.
        await Task.Yield();
        Before?.Invoke(step);
        change();
        After?.Invoke(step);
    }
}
