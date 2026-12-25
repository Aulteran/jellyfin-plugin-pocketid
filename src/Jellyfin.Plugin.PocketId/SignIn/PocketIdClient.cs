using System.Text.Json;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>Why a sign-in at Pocket ID did not count.</summary>
public enum SignInFailure
{
    /// <summary>Pocket ID could not be reached, or its published settings are wrong.</summary>
    Unreachable,

    /// <summary>Pocket ID's answer or ID token did not pass the checks.</summary>
    NotTrusted,

    /// <summary>The person is not in the configured group.</summary>
    NotInGroup,
}

/// <summary>The sign-in at Pocket ID did not succeed.</summary>
/// <param name="failure">What to tell the person.</param>
/// <param name="reason">A fixed word for the log. Never text from a response, which could hold a token.</param>
public sealed class PocketIdSignInException(SignInFailure failure, string reason) : Exception(reason)
{
    /// <summary>Gets what to tell the person.</summary>
    public SignInFailure Failure { get; } = failure;
}

/// <summary>A sign-in that has been sent to Pocket ID.</summary>
/// <param name="State">The OAuth state, which comes back in the callback's address.</param>
/// <param name="Verifier">The PKCE verifier. Without it the code is worth nothing.</param>
/// <param name="Nonce">The nonce the ID token must repeat.</param>
/// <param name="StartedAt">When.</param>
public sealed record AuthorizationAttempt(string State, string Verifier, string Nonce, DateTimeOffset StartedAt)
{
    /// <summary>Leaves the secrets out.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(AuthorizationAttempt);
}

/// <summary>Talks to Pocket ID: code flow with PKCE, state and nonce.</summary>
public sealed class PocketIdClient : IDisposable
{
    private static readonly TimeSpan DiscoveryLifetime = TimeSpan.FromMinutes(10);

    /// <summary>The shortest time until it asks again after Pocket ID gave no usable answer.</summary>
    private static readonly TimeSpan DiscoveryPause = TimeSpan.FromSeconds(5);

    private static readonly string[] KnownOAuthErrors =
    [
        "invalid_client", "invalid_grant", "invalid_request", "invalid_scope", "unauthorized_client",
        "unsupported_grant_type", "access_denied",
    ];

    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly SocketsHttpHandler _handler = new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    private (PocketIdSettings Settings, DateTimeOffset LoadedAt, Task<OidcClient> Client)? _cached;

    /// <summary>Initializes a new instance of the <see cref="PocketIdClient"/> class.</summary>
    /// <param name="time">The clock.</param>
    public PocketIdClient(TimeProvider time) => _time = time;

    /// <summary>Prepares the address to send the browser to.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The address, and what is needed to finish.</returns>
    /// <exception cref="PocketIdSignInException">Pocket ID cannot be used.</exception>
    public async Task<(string Address, AuthorizationAttempt Attempt)> StartAsync(PocketIdSettings settings)
    {
        var client = await GetClientAsync(settings).ConfigureAwait(false);
        var nonce = Secrets.New();
        var state = await client.PrepareLoginAsync(new Parameters { { "nonce", nonce } }).ConfigureAwait(false);
        return state.IsError
            ? throw new PocketIdSignInException(SignInFailure.Unreachable, "authorization_request_failed")
            : (state.StartUrl, new AuthorizationAttempt(state.State, state.CodeVerifier, nonce, _time.GetUtcNow()));
    }

    /// <summary>Exchanges the code and checks the ID token and the group.</summary>
    /// <param name="settings">The settings, which must be those the attempt began with.</param>
    /// <param name="attempt">The attempt the answer belongs to.</param>
    /// <param name="query">The callback's query string.</param>
    /// <param name="cancellationToken">Stops waiting for Pocket ID.</param>
    /// <returns>Who signed in.</returns>
    /// <exception cref="PocketIdSignInException">The sign-in does not count.</exception>
    public async Task<PocketIdIdentity> FinishAsync(
        PocketIdSettings settings, AuthorizationAttempt attempt, string query, CancellationToken cancellationToken)
    {
        // Pocket ID looks up the groups while it answers the request that follows.
        var askedAt = _time.GetUtcNow();
        LoginResult result;
        try
        {
            var client = await GetClientAsync(settings).ConfigureAwait(false);
            var state = new AuthorizeState
            {
                State = attempt.State,
                CodeVerifier = attempt.Verifier,
                RedirectUri = CallbackUrl(settings),
            };
            result = await client.ProcessResponseAsync(query, state, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not PocketIdSignInException)
        {
            throw new PocketIdSignInException(SignInFailure.Unreachable, "request_failed_" + exception.GetType().Name);
        }

        if (result.IsError)
        {
            throw NotTrusted(Classify(result.Error));
        }

        // From here on read only the token that was checked. OidcClient accepts an answer without one.
        if (string.IsNullOrEmpty(result.IdentityToken))
        {
            throw NotTrusted("id_token_missing");
        }

        using var payload = JsonDocument.Parse(
            Base64UrlEncoder.DecodeBytes(new JsonWebToken(result.IdentityToken).EncodedPayload));
        var token = payload.RootElement;
        if (Text(token, "nonce") != attempt.Nonce)
        {
            throw NotTrusted("id_token_wrong_nonce");
        }

        var subject = Text(token, "sub");
        if (!PersonKey.IsValidSubject(subject))
        {
            throw NotTrusted("id_token_without_sub");
        }

        // Exactly this name, in a list. No claim, or one of another shape, means no access.
        if (!token.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array
            || !groups.EnumerateArray().Any(g => g.ValueKind == JsonValueKind.String
                && string.Equals(g.GetString(), settings.GroupName, StringComparison.Ordinal)))
        {
            throw new PocketIdSignInException(SignInFailure.NotInGroup, "not_in_group");
        }

        var session = Text(token, "sid");
        return new PocketIdIdentity(
            new PersonKey(settings.IssuerUrl, subject!),
            Text(token, "preferred_username"),
            session is { Length: > 0 and <= 255 } ? session : null)
        {
            AskedAt = askedAt,
            StartedAt = attempt.StartedAt,
            Picture = Text(token, "picture"),
        };
    }

    /// <summary>Makes a client with the limits for all requests to Pocket ID.</summary>
    /// <returns>The client.</returns>
    public HttpClient CreateHttpClient() => new(_handler, disposeHandler: false)
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();

    private static string CallbackUrl(PocketIdSettings settings) => settings.PublicUrl + "/PocketId/callback";

    private static PocketIdSignInException NotTrusted(string reason) => new(SignInFailure.NotTrusted, reason);

    private static string? Text(JsonElement token, string claim) =>
        token.TryGetProperty(claim, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>OidcClient's error can contain the whole token response, so only words we know are passed on.</summary>
    private static string Classify(string error) =>
        IdTokenValidator.Errors.Concat(KnownOAuthErrors).FirstOrDefault(e => error.Contains(e, StringComparison.Ordinal))
        ?? "token_response_refused";

    /// <summary>
    /// Anyone can start a sign-in and send a made-up answer, so neither may cost Pocket ID a request for its settings and keys
    /// each time. All callers share one client, and one attempt to load them.
    /// </summary>
    private async Task<OidcClient> GetClientAsync(PocketIdSettings settings)
    {
        Task<OidcClient> client;
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_cached is not { } cached || cached.Settings != settings
                || cached.LoadedAt + (cached.Client.IsFaulted ? DiscoveryPause : DiscoveryLifetime) <= now)
            {
                cached = (settings, now, LoadAsync(settings));
                _cached = cached;
            }

            client = cached.Client;
        }

        try
        {
            return await client.ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not PocketIdSignInException)
        {
            throw new PocketIdSignInException(SignInFailure.Unreachable, "discovery_failed_" + exception.GetType().Name);
        }
    }

    private async Task<OidcClient> LoadAsync(PocketIdSettings settings)
    {
        var client = CreateClient(settings);
        // The first request loads the settings; its result is not used.
        await client.PrepareLoginAsync().ConfigureAwait(false);
        return client;
    }

    /// <summary>Loads the settings and keys again at once, so a changed key needs no restart.</summary>
    private async Task<ProviderInformation> ReloadAsync(PocketIdSettings settings)
    {
        var client = LoadAsync(settings);
        var provider = (await client.ConfigureAwait(false)).Options.ProviderInformation;
        lock (_lock)
        {
            _cached = (settings, _time.GetUtcNow(), client);
        }

        return provider;
    }

    private OidcClient CreateClient(PocketIdSettings settings) => new(new OidcClientOptions
    {
        // OidcClient writes codes and claims to its log, so it keeps the default logger, which writes nothing.
        Authority = settings.IssuerUrl,
        ClientId = settings.ClientId,
        ClientSecret = settings.ClientSecret,
        RedirectUri = CallbackUrl(settings),
        Scope = "openid profile groups",
        StateLength = 32,
        LoadProfile = false,
        RefreshDiscoveryDocumentForLogin = false,
        // It would let anyone make Pocket ID store a request without signing in.
        DisablePushedAuthorization = true,
        IdentityTokenValidator = new IdTokenValidator(() => ReloadAsync(settings)),
        // The validator does it.
        RefreshDiscoveryOnSignatureFailure = false,
        HttpClientFactory = _ => CreateHttpClient(),
    });
}
