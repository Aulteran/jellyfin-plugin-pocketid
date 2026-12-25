using System.Net;
using System.Reflection;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Plugin.PocketId.Accounts;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Authentication;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>How the plugin asks Jellyfin about a password. The lab tests do it with the real one.</summary>
public sealed class JellyfinPasswordTests
{
    private static readonly ClientDevice Device = new("device-1", "Firefox", IPAddress.Parse("192.0.2.7"));

    private readonly User _user = new("alice", "provider", "reset");
    private readonly List<object?> _events = [];
    private object?[] _asked = [];
    private Func<User?> _answer = () => null;

    [Fact]
    public async Task A_wrong_password_is_reported_like_one_at_the_login_page()
    {
        Assert.False(await CheckAsync());
        Assert.Equal(["alice", "guess", "192.0.2.7", false], _asked);
        var report = Assert.IsType<AuthenticationRequestEventArgs>(Assert.Single(_events));
        Assert.Equal(("alice", "192.0.2.7", "device-1", "Firefox"), (report.Username, report.RemoteEndPoint, report.DeviceId, report.DeviceName));
    }

    [Fact]
    public async Task Only_the_account_itself_counts()
    {
        _answer = () => _user;
        Assert.True(await CheckAsync());
        _answer = () => new User("alice", "provider", "reset");
        Assert.False(await CheckAsync());
        Assert.Empty(_events);
    }

    [Fact]
    public async Task What_Jellyfin_refuses_after_a_right_password_is_no_wrong_password()
    {
        _user.AddDefaultPermissions();
        _user.SetPermission(PermissionKind.IsDisabled, true);
        _answer = () => throw new SecurityException("no");
        Assert.Equal(SignInRefusal.AccountDisabled, (await Assert.ThrowsAsync<SignInRefusedException>(CheckAsync)).Refusal);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task The_text_of_another_plugins_error_is_not_passed_on()
    {
        _answer = () => throw new FormatException("cannot parse 'guess'");
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(CheckAsync);
        Assert.DoesNotContain("guess", exception.ToString(), StringComparison.Ordinal);
        Assert.Contains(nameof(FormatException), exception.Message, StringComparison.Ordinal);
    }

    private async Task<bool> CheckAsync()
    {
        var users = Create<IUserManager>((method, arguments) => method.Name switch
        {
            nameof(IUserManager.GetUserById) => _user,
            nameof(IUserManager.AuthenticateUser) => Answer(arguments),
            _ => throw new NotSupportedException(method.Name),
        });
        var events = Create<IEventManager>((_, arguments) =>
        {
            _events.Add(arguments[0]);
            return Task.CompletedTask;
        });
        var host = Create<IServerApplicationHost>((_, _) => "12.0.0");
        var server = new JellyfinServer(users, null!, events, null!, null!, null!, null!, host, null!);
        return await server.CheckPasswordAsync(_user.Id, "guess", Device);
    }

    private Task<User?> Answer(object?[] arguments)
    {
        _asked = arguments;
        return Task.FromResult(_answer());
    }

    private static T Create<T>(Func<MethodInfo, object?[], object?> call)
        where T : class
    {
        var made = DispatchProxy.Create<T, Fake<T>>();
        ((Fake<T>)(object)made).Call = call;
        return made;
    }

    /// <summary>Answers the calls of an interface that has too many members to write them all down.</summary>
    /// <typeparam name="T">The interface.</typeparam>
    public class Fake<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[], object?> Call { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Call(targetMethod!, args ?? []);
    }
}
