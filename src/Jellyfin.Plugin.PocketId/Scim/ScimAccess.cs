using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Scim;

/// <summary>Makes, removes and checks the SCIM token.</summary>
/// <param name="store">The stored state.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
public sealed class ScimAccess(StateStore store, TimeProvider time, ILogger<ScimAccess> logger) : IDisposable
{
    private const string Scheme = "Bearer ";
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _waiting = new(16, 16);
    private readonly Lock _lock = new();
    private DateTimeOffset? _loggedAt;

    /// <summary>Gets when someone last came with a wrong token or none. In memory only, since anyone can cause it.</summary>
    public DateTimeOffset? LastRefusedAt { get; private set; }

    /// <summary>Makes a token and turns SCIM on. An older token stops working.</summary>
    /// <returns>The token. It is not stored, so nobody can read it again.</returns>
    public string CreateToken()
    {
        var token = Secrets.New();
        store.Update(s => s with
        {
            Scim = s.Scim with { TokenHash = Secrets.Hash(token), TokenCreatedAt = time.GetUtcNow() },
        });
        Log.ScimTokenCreated(logger);
        return token;
    }

    /// <summary>Turns SCIM off. The accounts stay as they are.</summary>
    public void RevokeToken()
    {
        store.Update(s => s with { Scim = s.Scim with { TokenHash = null, TokenCreatedAt = null } });
        Log.ScimTokenRevoked(logger);
    }

    /// <inheritdoc />
    public void Dispose() => _waiting.Dispose();

    /// <summary>Checks the token of a request.</summary>
    /// <param name="request">The request.</param>
    /// <returns>Whether it is the right one.</returns>
    /// <exception cref="StoreUnavailableException">The stored data cannot be used.</exception>
    internal bool IsAllowed(HttpRequest request)
    {
        var expected = store.Current.Scim.TokenHash;
        return request.Headers.Authorization is [{ Length: <= 256 } header]
            && header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            // Both are hashes, so the time says nothing about the token.
            && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(Secrets.Hash(header[Scheme.Length..])), Encoding.ASCII.GetBytes(expected ?? string.Empty));
    }

    /// <summary>
    /// Makes a wrong guess slow. The token has 256 random bits, which is what protects it; this only keeps
    /// guessing from costing much here. Nobody is blocked, so an attacker cannot keep Pocket ID out: the right token
    /// never gets here.
    /// </summary>
    /// <param name="cancellationToken">Ends the wait when the caller has gone.</param>
    /// <returns>A task.</returns>
    internal async Task RefuseAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        bool log;
        lock (_lock)
        {
            LastRefusedAt = now;
            log = _loggedAt is null || now - _loggedAt >= QuietTime;
            _loggedAt = log ? now : _loggedAt;
        }

        if (log)
        {
            Log.ScimUnauthorized(logger);
        }

        if (!_waiting.Wait(0, CancellationToken.None))
        {
            return;
        }

        try
        {
            await Task.Delay(Delay, time, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Nobody is there to answer.
        }
        finally
        {
            _waiting.Release();
        }
    }
}

/// <summary>
/// Lets only requests with the SCIM token through, before anything of the request is read. A missing
/// token, a wrong one and SCIM being off all get the same answer.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ScimTokenAttribute : Attribute, IAsyncAuthorizationFilter
{
    /// <inheritdoc />
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var access = (ScimAccess)http.RequestServices.GetService(typeof(ScimAccess))!;
        try
        {
            if (!access.IsAllowed(http.Request))
            {
                await access.RefuseAsync(http.RequestAborted).ConfigureAwait(false);
                context.Result = ScimResult.Error(401, null, "The request is not authorized.");
            }
        }
        catch (StoreUnavailableException)
        {
            context.Result = ScimResult.Error(503, null, "The service is not available.");
        }
    }
}
