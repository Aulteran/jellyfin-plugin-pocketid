using System.Text.Json.Serialization;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Scim;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.State;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Admin;

/// <summary>What Jellyfin administrators can see and change. The client secret goes in and never comes out.</summary>
/// <param name="store">The stored state.</param>
/// <param name="accounts">The accounts.</param>
/// <param name="scim">The SCIM token.</param>
/// <param name="server">Jellyfin.</param>
/// <param name="warnings">The warnings.</param>
/// <param name="connection">The connection test.</param>
/// <param name="button">The login button.</param>
/// <param name="logger">The logger.</param>
[Route("PocketId/admin")]
[SecureResponse]
public sealed class AdminController(
    StateStore store,
    AccountService accounts,
    ScimAccess scim,
    IJellyfinServer server,
    AdminWarnings warnings,
    ConnectionTest connection,
    LoginButton button,
    ILogger<AdminController> logger) : ControllerBase
{
    /// <summary>Says whether the plugin can work. Answers even when the stored data is damaged.</summary>
    /// <returns>The status.</returns>
    [HttpGet("status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public IActionResult Status() => Ok(new StatusResponse
    {
        Store = store.Condition.ToString(),
        IsSetUp = store.Condition == StoreCondition.Ready && store.Current.Settings is not null,
        JellyfinVersion = server.GetVersion().ToString(),
        LastTestedVersion = Compatibility.LastTested.ToString(),
        IsNewerThanTested = Compatibility.IsNewerThanTested(server.GetVersion()),
    });

    /// <summary>Gets the settings without the client secret.</summary>
    /// <returns>The settings.</returns>
    [HttpGet("settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetSettings() => RunAsync(() =>
    {
        var settings = store.Current.Settings;
        return Task.FromResult<IActionResult>(Ok(new SettingsResponse
        {
            PublicUrl = settings?.PublicUrl,
            IssuerUrl = settings?.IssuerUrl,
            ClientId = settings?.ClientId,
            HasClientSecret = settings is not null,
            GroupName = settings?.GroupName,
            RecoveryAdminId = settings?.RecoveryAdminId,
            ScimGroupId = settings?.ScimGroupId,
            CallbackUrl = settings is null ? null : settings.PublicUrl + "/PocketId/callback",
            LogoutUrl = settings is null ? null : settings.PublicUrl + "/PocketId/backchannel-logout",
        }));
    });

    /// <summary>Replaces the settings.</summary>
    /// <param name="body">The settings. Leave the secret out to keep it.</param>
    /// <returns>Nothing, or what is wrong by field name.</returns>
    [HttpPut("settings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(16384)]
    public Task<IActionResult> PutSettings([FromBody] SettingsRequest? body) => RunAsync(async () =>
    {
        if (body is null)
        {
            return Refuse(Refusal.BadRequest);
        }

        var input = new SettingsInput(
            body.PublicUrl, body.IssuerUrl, body.ClientId, body.ClientSecret, body.GroupName, body.RecoveryAdminId, body.ScimGroupId);
        try
        {
            await accounts.SaveSettingsAsync(stored =>
                SettingsRules.TryCreate(input, stored, out var settings, out var problems)
                    ? settings
                    : throw new InvalidSettingsException(problems)).ConfigureAwait(false);
        }
        catch (InvalidSettingsException exception)
        {
            return BadRequest(new { errors = exception.Problems });
        }

        Log.SettingsChanged(logger);
        if (store.Current.Passwords.Mode == PasswordMode.RefuseEveryone)
        {
            UpdateLoginPresentation();
        }
        return NoContent();
    });

    /// <summary>Lists the links.</summary>
    /// <returns>The links.</returns>
    [HttpGet("links")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetLinks() => RunAsync(() => Task.FromResult<IActionResult>(Ok(store.Current.Links.Select(l => new LinkEntry
    {
        Issuer = l.Person.Issuer,
        Subject = l.Person.Subject,
        Username = l.Username,
        UserId = l.UserId,
        LinkedAt = l.LinkedAt,
        CreatedByPlugin = l.CreatedByPlugin,
        Access = l.Access.ToString(),
        DisabledByPlugin = l.DisabledByPlugin,
    }))));

    /// <summary>Links a Jellyfin user to a Pocket ID user of the configured issuer.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <param name="body">The Pocket ID user ID.</param>
    /// <returns>Nothing.</returns>
    [HttpPut("links/{userId:guid}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> PutLink(Guid userId, [FromBody] PersonRequest? body) => RunAsync(async () =>
    {
        if (FindPerson(body?.Subject) is not { } person)
        {
            return Refuse(Refusal.BadRequest);
        }

        await accounts.LinkAsync(person, userId).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Removes a link and ends every session of the account, also the caller's own if it is theirs.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <returns>Nothing. The status is 202 if the link is gone and some sessions may still be open, see the warnings.</returns>
    [HttpDelete("links/{userId:guid}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> DeleteLink(Guid userId) => RunAsync(async () =>
    {
        return await accounts.UnlinkAsync(userId).ConfigureAwait(false) ? NoContent() : Accepted();
    });

    /// <summary>Lists the people who wait for a decision.</summary>
    /// <returns>The people.</returns>
    [HttpGet("waiting")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetWaiting() => RunAsync(() => Task.FromResult<IActionResult>(Ok(store.Current.Waiting.Select(w => new WaitingEntry
    {
        Issuer = w.Person.Issuer,
        Subject = w.Person.Subject,
        Username = w.Username,
        Reason = w.Reason.ToString(),
        Since = w.Since,
    }))));

    /// <summary>
    /// Creates an account with another name for a waiting person. To give them an existing account
    /// instead, use <see cref="PutLink"/>.
    /// </summary>
    /// <param name="body">The Pocket ID user ID and the new Jellyfin username.</param>
    /// <returns>The Jellyfin user ID.</returns>
    [HttpPost("waiting/create")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> CreateWaiting([FromBody] PersonRequest? body) => RunAsync(async () =>
    {
        if (FindPerson(body?.Subject) is not { } person || body!.Username is not { Length: > 0 } username)
        {
            return Refuse(Refusal.BadRequest);
        }

        var userId = await accounts.CreateForWaitingAsync(person, username).ConfigureAwait(false);
        return Ok(new { userId });
    });

    /// <summary>Forgets a waiting person.</summary>
    /// <param name="body">The Pocket ID user ID.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("waiting/dismiss")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> DismissWaiting([FromBody] PersonRequest? body) => RunAsync(async () =>
    {
        if (FindPerson(body?.Subject) is not { } person)
        {
            return Refuse(Refusal.BadRequest);
        }

        await accounts.DismissWaitingAsync(person).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Lists what an administrator should know about.</summary>
    /// <returns>The warnings.</returns>
    [HttpGet("warnings")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetWarnings() => RunAsync(() => Task.FromResult<IActionResult>(Ok(warnings.Find())));

    /// <summary>Lists Jellyfin's users with what the page needs to know about them.</summary>
    /// <returns>The users.</returns>
    [HttpGet("users")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetUsers() => RunAsync(() =>
    {
        var state = store.Current;
        return Task.FromResult<IActionResult>(Ok(server.GetUsers().OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).Select(u => new UserEntry
        {
            Id = u.Id,
            Name = u.Name,
            IsAdministrator = u.IsAdministrator,
            IsDisabled = u.IsDisabled,
            IsLinked = state.LinkOf(u.Id) is not null,
            CanBeRecoveryAdmin = accounts.IsUsableForRecovery(u.Id),
            NeedsPassword = state.LinkOf(u.Id) is null && state.Settings?.RecoveryAdminId != u.Id,
        })));
    });

    /// <summary>Checks that this server can reach Pocket ID. It does not check the client ID or secret.</summary>
    /// <param name="body">The address, if it is not the stored one.</param>
    /// <returns>A fixed word for the result, or what is wrong with the address.</returns>
    [HttpPost("connection-test")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> TestConnection([FromBody] ConnectionRequest? body) => RunAsync(async () =>
        SettingsRules.CheckIssuerUrl(body?.IssuerUrl ?? store.Current.Settings?.IssuerUrl, out var problems) is { } issuer
            ? Ok(new { result = (await connection.RunAsync(issuer, HttpContext.RequestAborted).ConfigureAwait(false)).ToString() })
            : BadRequest(new { errors = problems }));

    /// <summary>Says whether Jellyfin's login page has the button.</summary>
    /// <returns>The state of the button.</returns>
    [HttpGet("login-button")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetLoginButton() => RunAsync(() => Task.FromResult(DescribeLoginButton()));

    /// <summary>Adds the button to Jellyfin's login page, or corrects its address.</summary>
    /// <returns>The state of the button.</returns>
    [HttpPost("login-button")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> AddLoginButton() => RunAsync(() =>
    {
        if (store.Current.Settings is { } settings)
        {
            button.Add(settings.PublicUrl);
        }

        return Task.FromResult(DescribeLoginButton());
    });

    /// <summary>Removes the button from Jellyfin's login page, and nothing else.</summary>
    /// <returns>The state of the button.</returns>
    [HttpDelete("login-button")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> RemoveLoginButton() => RunAsync(() =>
    {
        button.Remove();
        return Task.FromResult(DescribeLoginButton());
    });

    /// <summary>Says whose password is refused.</summary>
    /// <returns>The setting.</returns>
    [HttpGet("passwords")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetPasswords() => RunAsync(() => Task.FromResult<IActionResult>(Ok(DescribePasswords())));

    /// <summary>Changes whose password is refused. The recovery administrator's never is.</summary>
    /// <param name="body">The setting.</param>
    /// <returns>The setting, with the accounts that could not be changed yet.</returns>
    [HttpPut("passwords")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(262144)]
    public Task<IActionResult> PutPasswords([FromBody] PasswordsRequest? body) => RunAsync(async () =>
    {
        // Only the names: Enum.Parse would take numbers and lists too.
        var modes = Enum.GetValues<PasswordMode>().Where(m => m.ToString() == body?.Mode).ToList();
        if (modes is not [var mode])
        {
            return Refuse(Refusal.BadRequest);
        }

        await accounts.SetPasswordsAsync(mode, body!.Selected).ConfigureAwait(false);
        UpdateLoginPresentation();
        return Ok(DescribePasswords());
    });

    /// <summary>Says how SCIM is doing, and which groups Pocket ID has sent.</summary>
    /// <returns>The state of SCIM.</returns>
    [HttpGet("scim")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> GetScim() => RunAsync(() =>
    {
        var (state, settings) = (store.Current.Scim, store.Current.Settings);
        return Task.FromResult<IActionResult>(Ok(new ScimResponse
        {
            IsOn = state.TokenHash is not null,
            Endpoint = settings is null ? null : settings.PublicUrl + "/PocketId/scim/v2",
            TokenCreatedAt = state.TokenCreatedAt,
            LastContactAt = state.LastContactAt,
            LastFailure = state.LastFailure?.Problem.ToString(),
            LastFailureAt = state.LastFailure?.At,
            LastRefusedAt = scim.LastRefusedAt,
            Groups = [.. state.Groups.Select(g => new ScimGroupEntry
            {
                Id = g.Id,
                DisplayName = g.DisplayName,
                IsConfigured = g.Id == settings?.ScimGroupId,
            })],
        }));
    });

    /// <summary>Makes a SCIM token, which turns SCIM on. An older token stops working.</summary>
    /// <returns>The token. It is shown only here.</returns>
    [HttpPost("scim/token")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> CreateScimToken() => RunAsync(() => Task.FromResult<IActionResult>(
        store.Current.Settings is null ? Refuse(Refusal.NotSetUp) : Ok(new { token = scim.CreateToken() })));

    /// <summary>Revokes the SCIM token, which turns SCIM off.</summary>
    /// <returns>Nothing.</returns>
    [HttpDelete("scim/token")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public Task<IActionResult> RevokeScimToken() => RunAsync(() =>
    {
        scim.RevokeToken();
        return Task.FromResult<IActionResult>(NoContent());
    });

    private static ObjectResult Refuse(Refusal refusal) => new(new RefusalResponse
    {
        Error = refusal.Code,
        Title = refusal.Title,
        Message = refusal.Message,
    }) { StatusCode = refusal.Status };

    private void UpdateLoginPresentation()
    {
        var state = store.Current;
        button.TrySetPasswordPresentation(state.Passwords.Mode == PasswordMode.RefuseEveryone ? state.Settings?.PublicUrl : null, logger);
    }

    private static async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception exception) when (Refusal.From(exception) is not null)
        {
            return Refuse(Refusal.From(exception)!);
        }
    }

    private IActionResult DescribeLoginButton() => store.Current.Settings is { } settings
        ? Ok(new LoginButtonResponse
        {
            State = button.Find(settings.PublicUrl).State.ToString(),
            Html = LoginButton.Create(settings.PublicUrl),
        })
        : Refuse(Refusal.NotSetUp);

    private PasswordsResponse DescribePasswords()
    {
        var passwords = store.Current.Passwords;
        return new PasswordsResponse
        {
            Mode = passwords.Mode.ToString(),
            Selected = passwords.Selected,
            Pending = accounts.FindPasswordsPending(),
        };
    }

    private PersonKey? FindPerson(string? subject) =>
        PersonKey.IsValidSubject(subject) && store.Current.Settings is { } settings
            ? new PersonKey(settings.IssuerUrl, subject!)
            : null;

    private sealed class InvalidSettingsException(Dictionary<string, string> problems) : Exception
    {
        public Dictionary<string, string> Problems { get; } = problems;
    }
}
