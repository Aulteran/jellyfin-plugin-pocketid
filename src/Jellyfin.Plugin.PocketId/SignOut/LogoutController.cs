using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.SignOut;

/// <summary>Receives OpenID Connect back-channel logouts from Pocket ID.</summary>
/// <param name="store">The stored state.</param>
/// <param name="reader">Checks the tokens.</param>
/// <param name="accounts">The accounts.</param>
/// <param name="refusals">Limits what refused requests write to the log.</param>
/// <param name="logger">The logger.</param>
[Route("PocketId")]
[SecureResponse]
public sealed class LogoutController(
    StateStore store,
    LogoutTokenReader reader,
    AccountService accounts,
    LogoutRefusals refusals,
    ILogger<LogoutController> logger) : ControllerBase
{
    /// <summary>Ends sessions.</summary>
    /// <param name="tokens">The token. More than one is wrong.</param>
    /// <returns>
    /// 200 when it is done, also if there was nothing to do. 400 when it would be useless to try again. 503 otherwise:
    /// Pocket ID then tries again.
    /// </returns>
    [HttpPost("backchannel-logout")]
    [AllowAnonymous]
    [Consumes("application/x-www-form-urlencoded")]
    [RequestSizeLimit(16384)]
    public async Task<IActionResult> Logout([FromForm(Name = "logout_token")] string[]? tokens)
    {
        try
        {
            if (store.Current.Settings is not { } settings)
            {
                throw new LogoutUnavailableException("not_set_up");
            }

            var logout = await reader.ReadAsync(tokens is [var token] ? token : null, settings).ConfigureAwait(false);
            await accounts.SignOutAsync(logout).ConfigureAwait(false);
            return Ok();
        }
        catch (LogoutRefusedException exception)
        {
            refusals.Log(logger, exception.Message);
            return BadRequest(new { error = "invalid_request" });
        }
        catch (Exception exception) when (exception is LogoutUnavailableException or StoreUnavailableException)
        {
            refusals.Log(logger, exception is LogoutUnavailableException ? exception.Message : "stored_data_unavailable");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception exception)
        {
            Log.LogoutFailed(logger, exception);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}

/// <summary>Anyone can send wrong tokens, so only one a minute is written to the log.</summary>
/// <param name="time">The clock.</param>
public sealed class LogoutRefusals(TimeProvider time)
{
    private static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private DateTimeOffset? _loggedAt;

    /// <summary>Writes to the log, unless that happened a moment ago.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="reason">A fixed word.</param>
    internal void Log(ILogger logger, string reason)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_loggedAt + QuietTime > now)
            {
                return;
            }

            _loggedAt = now;
        }

        PocketId.Log.LogoutRefused(logger, reason);
    }
}
