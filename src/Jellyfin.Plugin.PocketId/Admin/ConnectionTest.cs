using Duende.IdentityModel.Client;
using Jellyfin.Plugin.PocketId.SignIn;

namespace Jellyfin.Plugin.PocketId.Admin;

/// <summary>What the connection test found out. No more is said, because the server makes the request.</summary>
public enum ConnectionResult
{
    /// <summary>Pocket ID answered with usable settings and keys.</summary>
    Ok,

    /// <summary>Nothing answered in time.</summary>
    Unreachable,

    /// <summary>Something answered, but not a sign-in service.</summary>
    NotSignInService,

    /// <summary>A sign-in service answered and says that its address is another one.</summary>
    OtherAddress,

    /// <summary>Another test is running.</summary>
    Busy,
}

/// <summary>Reads Pocket ID's published settings and keys, as a sign-in does. Nothing secret is sent.</summary>
/// <param name="pocketId">Pocket ID.</param>
public sealed class ConnectionTest(PocketIdClient pocketId) : IDisposable
{
    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>Gets the time for the whole test.</summary>
    internal TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Tests an address.</summary>
    /// <param name="issuerUrl">The address, checked by <see cref="State.SettingsRules"/>.</param>
    /// <param name="cancellationToken">Ends the test when nobody waits for it any more.</param>
    /// <returns>The result.</returns>
    public async Task<ConnectionResult> RunAsync(string issuerUrl, CancellationToken cancellationToken)
    {
        if (!_running.Wait(0, CancellationToken.None))
        {
            return ConnectionResult.Busy;
        }

        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(Limit);
            using var client = pocketId.CreateHttpClient();
            using var request = new DiscoveryDocumentRequest { Address = issuerUrl };
            var answer = await client.GetDiscoveryDocumentAsync(request, limit.Token).ConfigureAwait(false);
            return !answer.IsError ? ConnectionResult.Ok : answer.ErrorType switch
            {
                ResponseErrorType.PolicyViolation => ConnectionResult.OtherAddress,
                ResponseErrorType.Exception when answer.Exception is HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded }
                    => ConnectionResult.NotSignInService,
                ResponseErrorType.Exception when answer.Exception is HttpRequestException or OperationCanceledException => ConnectionResult.Unreachable,
                _ => ConnectionResult.NotSignInService,
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return ConnectionResult.Unreachable;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _running.Dispose();
}
