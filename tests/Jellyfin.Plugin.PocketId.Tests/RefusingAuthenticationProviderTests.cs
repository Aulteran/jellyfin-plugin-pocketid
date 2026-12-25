using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.PocketId.Passwords;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Cryptography;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Jellyfin's side of refusing a password. What Jellyfin makes of it is tested in the lab.</summary>
public sealed class RefusingAuthenticationProviderTests
{
    private readonly RefusingAuthenticationProvider _provider = new(new Crypto());

    /// <summary>Jellyfin stores this name with every refused account.</summary>
    [Fact]
    public void The_name_never_changes()
    {
        Assert.Equal("Jellyfin.Plugin.PocketId.Passwords.RefusingAuthenticationProvider", RefusingAuthenticationProvider.Id);
        Assert.Equal(RefusingAuthenticationProvider.Id, typeof(RefusingAuthenticationProvider).FullName);
        Assert.True(_provider.IsEnabled);
    }

    [Fact]
    public async Task A_refused_password_does_not_count_as_a_wrong_one() =>
        await Assert.ThrowsAsync<SecurityException>(() => _provider.Authenticate("someone", "password", NewUser(RefusingAuthenticationProvider.Id)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("other")]
    public async Task For_anyone_else_it_is_an_ordinary_provider_that_does_not_know_them(string? provider)
    {
        await Assert.ThrowsAsync<AuthenticationException>(
            () => _provider.Authenticate("someone", "password", provider is null ? null : NewUser(provider)));
        await Assert.ThrowsAsync<AuthenticationException>(() => _provider.Authenticate("someone", "password"));
    }

    [Fact]
    public async Task A_password_can_be_changed_but_not_removed()
    {
        var user = NewUser(RefusingAuthenticationProvider.Id);
        user.Password = "old";
        foreach (var empty in new[] { null, string.Empty })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => _provider.ChangePassword(user, empty!));
        }

        Assert.Equal("old", user.Password);
        await _provider.ChangePassword(user, "new");
        Assert.Equal(new Crypto().CreatePasswordHash("new").ToString(), user.Password);
        Assert.Equal(RefusingAuthenticationProvider.Id, user.AuthenticationProviderId);
    }

    private static User NewUser(string provider) => new("someone", "provider", "reset") { AuthenticationProviderId = provider };

    private sealed class Crypto : ICryptoProvider
    {
        public string DefaultHashMethod => "TEST";

        public PasswordHash CreatePasswordHash(ReadOnlySpan<char> password) =>
            new("TEST", System.Text.Encoding.UTF8.GetBytes(password.ToString()));

        public bool Verify(PasswordHash hash, ReadOnlySpan<char> password) => throw new NotSupportedException();

        public byte[] GenerateSalt() => throw new NotSupportedException();

        public byte[] GenerateSalt(int length) => throw new NotSupportedException();
    }
}
