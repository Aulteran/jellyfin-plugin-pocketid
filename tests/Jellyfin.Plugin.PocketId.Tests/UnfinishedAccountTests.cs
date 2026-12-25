using System.Net;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Nobody gets into an account before it is ready, and nothing from that time gives access later.</summary>
public sealed class UnfinishedAccountTests : HostTest
{
    private const string Prefix = "pocketid-setup-";

    private static readonly string[] Steps =
        ["CreateAsync", "SecureNewAccountAsync", "EndAllSessionsAsync", "RenameAsync"];

    public static TheoryData<string> AllSteps() => [.. Steps];

    [Theory]
    [MemberData(nameof(AllSteps))]
    public async Task A_first_sign_in_leaves_only_its_own_sessions(string step)
    {
        // Between ending the sessions for the last time and enabling the account there is no other step.
        LeaveSessionAfter(step);
        var id = await PrepareAsync("alice");
        Assert.False(Host.Jellyfin.Find(id)!.IsDisabled);
        Assert.Equal(0, Host.Jellyfin.TokenCount);
    }

    [Theory]
    [MemberData(nameof(AllSteps))]
    public async Task An_account_that_was_cut_off_is_finished_without_the_sessions_of_before(string step)
    {
        Host.Jellyfin.After = at =>
        {
            if (at == step)
            {
                Host.Jellyfin.After = null;
                NewTokens();
                throw new IOException("cut off");
            }
        };
        await Assert.ThrowsAsync<IOException>(() => PrepareAsync("alice"));
        await Host.RestartAsync();
        NewTokens();
        await PrepareAsync("alice");
        Assert.Equal(0, Host.Jellyfin.TokenCount);
    }

    [Fact]
    public async Task An_account_that_was_cut_off_is_closed_again_at_the_start()
    {
        Host.Jellyfin.After = at =>
        {
            Host.Jellyfin.After = null;
            throw new IOException("cut off");
        };
        await Assert.ThrowsAsync<IOException>(() => PrepareAsync("alice"));
        var user = Assert.Single(Host.Jellyfin.Users);
        Host.Jellyfin.Change(user.Id, u => u with { IsDisabled = false, HasPassword = false });
        NewTokens();
        await Host.RestartAsync();
        Assert.True(Host.Jellyfin.Find(user.Id) is { IsDisabled: true, HasPassword: true });
        Assert.Equal(0, Host.Jellyfin.TokenCount);
    }

    [Fact]
    public async Task Creating_for_a_waiting_person_leaves_no_session()
    {
        var other = Host.Jellyfin.Add("alice");
        await Assert.ThrowsAsync<AccountProblemException>(() => PrepareAsync("alice"));
        List<string> tokens = [];
        Host.Jellyfin.After = step => tokens.AddRange(step == "RenameAsync" ? Host.Jellyfin.Users.Select(u => Host.Jellyfin.NewToken(u.Id)) : []);
        var id = await Host.Accounts.CreateForWaitingAsync(Person("alice").Person, "alice2");
        Assert.NotEqual(other.Id, id);
        Assert.Equal(id, await PrepareAsync("alice"));

        // The other account is none of the plugin's business.
        Assert.Equal(other.Id, Assert.Single(tokens.Select(Host.Jellyfin.UserOfToken).OfType<Guid>()));
    }

    [Fact]
    public async Task An_account_that_is_opened_again_has_no_session_from_the_time_it_was_closed()
    {
        var id = await PrepareAsync("alice");
        await Host.Accounts.ReceiveDeletionAsync(Person("alice").Person);
        Assert.True(Host.Jellyfin.Find(id)!.IsDisabled);

        // Jellyfin checks a password first and makes the token later, which can be after the account was closed.
        Host.Jellyfin.NewToken(id);
        Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await PrepareAsync("alice");
        Assert.False(Host.Jellyfin.Find(id)!.IsDisabled);
        Assert.Equal(0, Host.Jellyfin.TokenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_account_whose_opening_cannot_be_saved_is_closed_with_its_sessions(bool known)
    {
        if (known)
        {
            await PrepareAsync("alice");
            await Host.Accounts.ReceiveDeletionAsync(Person("alice").Person);
        }

        Host.Jellyfin.After = step =>
        {
            if (step == "SetDisabledAsync")
            {
                Host.Jellyfin.After = null;
                NewTokens();
                Host.FailWrites();
            }
        };
        await Assert.ThrowsAnyAsync<Exception>(() => PrepareAsync("alice"));
        Assert.True(Assert.Single(Host.Jellyfin.Users).IsDisabled);
        Assert.Equal(0, Host.Jellyfin.TokenCount);
        Host.AllowWrites();
    }

    [Theory]
    [InlineData("CreateAsync")]
    [InlineData("SecureNewAccountAsync")]
    [InlineData("RenameAsync")]
    public async Task No_password_is_even_checked_while_an_account_is_being_set_up(string step)
    {
        var answers = new List<HttpStatusCode>();
        Host.Jellyfin.After = at =>
        {
            if (at == step)
            {
                Host.Jellyfin.After = null;
                var user = Assert.Single(Host.Jellyfin.Users);
                answers.AddRange([PostAsync("AuthenticateByName", new { Username = user.Name }).GetAwaiter().GetResult(),
                    PostAsync($"{user.Id}/Authenticate", null).GetAwaiter().GetResult(),
                    PostAsync("ForgotPassword", new { EnteredUsername = user.Name }).GetAwaiter().GetResult()]);
            }
        };
        var id = await PrepareAsync("alice");
        Assert.Equal([HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden], answers);

        Assert.Equal(HttpStatusCode.OK, await PostAsync("AuthenticateByName", new { Username = "alice" }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync($"{id}/Authenticate", null));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("ForgotPassword", new { EnteredUsername = "alice" }));
    }

    [Theory]
    [InlineData(Prefix + "1")]
    [InlineData("POCKETID-SETUP-1")]
    public async Task Names_of_unfinished_accounts_are_refused_whatever_is_stored(string name)
    {
        Host.Jellyfin.Add(Prefix + "1");
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("AuthenticateByName", new { Username = name }));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("ForgotPassword", new { EnteredUsername = name }));
    }

    private static PocketIdIdentity Person(string name) =>
        new(new PersonKey("https://id.example.com", name), name, "sid-" + name) { AskedAt = DateTimeOffset.MaxValue, StartedAt = DateTimeOffset.MaxValue };

    private Task<Guid> PrepareAsync(string name) => Host.Accounts.PrepareSignInAsync(Person(name));

    private void LeaveSessionAfter(string step) => Host.Jellyfin.After = at =>
    {
        if (at == step)
        {
            Host.Jellyfin.After = null;
            NewTokens();
        }
    };

    private void NewTokens()
    {
        foreach (var user in Host.Jellyfin.Users)
        {
            Host.Jellyfin.NewToken(user.Id);
        }
    }

    private async Task<HttpStatusCode> PostAsync(string path, object? body)
    {
        using var response = await Browser.SendAsync(HttpMethod.Post, "/Users/" + path, body, null);
        return response.StatusCode;
    }
}
