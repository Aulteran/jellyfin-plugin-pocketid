using System.Text.Json;
using Duende.IdentityModel.Client;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.SignIn;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.SignOut;

/// <summary>A logout token is not acceptable. Sending it again would not help.</summary>
/// <param name="reason">A fixed word for the log. Never text from the token.</param>
public sealed class LogoutRefusedException(string reason) : Exception(reason);

/// <summary>A logout cannot be handled at the moment. Sending it again later can help.</summary>
/// <param name="reason">A fixed word for the log.</param>
public sealed class LogoutUnavailableException(string reason) : Exception(reason);

/// <summary>
/// Checks logout tokens. Anyone can send one, so everything that costs nothing is checked first, and Pocket ID is
/// asked for its keys only now and then, however many tokens arrive.
/// </summary>
/// <param name="pocketId">Pocket ID.</param>
/// <param name="time">The clock.</param>
public sealed class LogoutTokenReader(PocketIdClient pocketId, TimeProvider time)
{
    /// <summary>The event that makes a token a logout token.</summary>
    internal const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";

    private const string TokenType = "logout+jwt";
    private const int MaximumLength = 8192;

    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

    /// <summary>Pocket ID's are valid for 2 minutes. A limit keeps the memory of used tokens small.</summary>
    private static readonly TimeSpan MaximumLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KeyLifetime = TimeSpan.FromMinutes(10);

    /// <summary>The shortest time between two requests for the keys, whatever the reason.</summary>
    private static readonly TimeSpan KeyPause = TimeSpan.FromSeconds(5);

    /// <summary>Pocket ID waits 10 seconds for the answer to its logout request.</summary>
    private static readonly TimeSpan KeyTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private KeyRequest? _keys;

    /// <summary>Checks a token.</summary>
    /// <param name="token">The token.</param>
    /// <param name="settings">The settings.</param>
    /// <returns>What Pocket ID said.</returns>
    /// <exception cref="LogoutRefusedException">The token is not acceptable.</exception>
    /// <exception cref="LogoutUnavailableException">Pocket ID's keys are not available.</exception>
    public async Task<PocketIdLogout> ReadAsync(string? token, PocketIdSettings settings)
    {
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        if (token is not { Length: > 0 and <= MaximumLength } || !handler.CanReadToken(token))
        {
            throw new LogoutRefusedException("malformed");
        }

        JsonWebToken untrusted;
        PocketIdLogout logout;
        try
        {
            untrusted = handler.ReadJsonWebToken(token);
            using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(untrusted.EncodedPayload));
            logout = CheckContent(untrusted, payload.RootElement, settings);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or JsonException
            or InvalidOperationException or SecurityTokenException)
        {
            throw new LogoutRefusedException("malformed");
        }

        // Nothing above is worth anything until the signature is checked. It covers what was read.
        var keys = await GetKeysAsync(settings, untrusted.Kid).ConfigureAwait(false);
        return await IsSignedAsync(token, keys.Issuer, settings.ClientId, keys.Keys).ConfigureAwait(false)
            ? logout
            : throw new LogoutRefusedException("wrong_signature");
    }

    /// <summary>
    /// Checks the signature, and with the library the type, algorithm, issuer and audience once more, independently of
    /// <see cref="CheckContent"/>. An ID token has the same signature, so the type matters most.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <param name="issuer">Pocket ID's name for itself.</param>
    /// <param name="clientId">The client.</param>
    /// <param name="keys">Pocket ID's keys.</param>
    /// <returns>Whether Pocket ID made this logout token for this client.</returns>
    internal static async Task<bool> IsSignedAsync(string token, string issuer, string clientId, IEnumerable<SecurityKey> keys)
    {
        var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = clientId,
            IssuerSigningKeys = keys,
            ValidAlgorithms = IdTokenValidator.Algorithms,
            ValidTypes = [TokenType],
            RequireSignedTokens = true,
            // Checked above, by the plugin's clock.
            ValidateLifetime = false,
        }).ConfigureAwait(false);
        return result.IsValid;
    }

    private static string? Text(JsonElement payload, string claim)
    {
        if (!payload.TryGetProperty(claim, out var value))
        {
            return null;
        }

        // One that is there and cannot be used is never treated as one that is not there.
        return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 255 } text
            ? text
            : throw new LogoutRefusedException("wrong_" + claim);
    }

    private static DateTimeOffset Time(JsonElement payload, string claim) =>
        payload.TryGetProperty(claim, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetDouble(out var seconds) && seconds is >= 0 and < 253402300800
            ? DateTimeOffset.UnixEpoch.AddSeconds(seconds)
            : throw new LogoutRefusedException("wrong_" + claim);

    private PocketIdLogout CheckContent(JsonWebToken token, JsonElement payload, PocketIdSettings settings)
    {
        Require(IdTokenValidator.Algorithms.Contains(token.Alg, StringComparer.Ordinal), "wrong_algorithm");
        Require(token.Typ == TokenType, "wrong_type");
        Require(!string.IsNullOrEmpty(token.Kid), "without_key_id");
        Require(Text(payload, "iss")?.TrimEnd('/') == settings.IssuerUrl, "wrong_issuer");
        Require(token.Audiences.SequenceEqual([settings.ClientId]), "wrong_audience");
        var (now, issued, expires) = (time.GetUtcNow(), Time(payload, "iat"), Time(payload, "exp"));
        Require(expires + ClockSkew > now, "expired");
        Require(issued - ClockSkew <= now && expires > issued && expires - issued <= MaximumLifetime, "wrong_lifetime");
        Require(
            payload.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Object
            && events.TryGetProperty(LogoutEvent, out var logout) && logout.ValueKind == JsonValueKind.Object,
            "without_event");
        // It would be an ID token that somebody passes off as a logout token.
        Require(!payload.TryGetProperty("nonce", out _), "with_nonce");
        var (subject, session) = (Text(payload, "sub"), Text(payload, "sid"));
        Require(subject is null ? session is not null : PersonKey.IsValidSubject(subject), "wrong_sub");
        return new PocketIdLogout(
            settings.IssuerUrl, subject, session, Text(payload, "jti") ?? throw new LogoutRefusedException("wrong_jti"),
            expires + ClockSkew);
    }

    private static void Require(bool isRight, string reason)
    {
        if (!isRight)
        {
            throw new LogoutRefusedException(reason);
        }
    }

    private async Task<IssuerKeys> GetKeysAsync(PocketIdSettings settings, string keyId)
    {
        Task<IssuerKeys> request;
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (_keys?.IssuerUrl != settings.IssuerUrl || (!IsUsable(_keys, keyId, now) && _keys.StartedAt + KeyPause <= now))
            {
                _keys = new KeyRequest(settings.IssuerUrl, now, LoadKeysAsync(settings));
            }

            request = _keys.Keys;
        }

        IssuerKeys keys;
        try
        {
            keys = await request.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new LogoutUnavailableException("keys_unavailable_" + exception.GetType().Name);
        }

        // Pocket ID can have a new key since the last look, so this is not final.
        return keys.Has(keyId) ? keys : throw new LogoutUnavailableException("unknown_key");
    }

    private static bool IsUsable(KeyRequest request, string keyId, DateTimeOffset now) =>
        request.StartedAt + KeyLifetime > now
        && (!request.Keys.IsCompleted || (request.Keys.IsCompletedSuccessfully && request.Keys.Result.Has(keyId)));

    private async Task<IssuerKeys> LoadKeysAsync(PocketIdSettings settings)
    {
        using var stop = new CancellationTokenSource(KeyTimeout);
        using var http = pocketId.CreateHttpClient();
        using var request = new DiscoveryDocumentRequest { Address = settings.IssuerUrl };
        var document = await http.GetDiscoveryDocumentAsync(request, stop.Token).ConfigureAwait(false);
        return document is { IsError: false, Issuer: { } issuer, KeySet.RawData: { } keys }
            ? new IssuerKeys(issuer, [.. new Microsoft.IdentityModel.Tokens.JsonWebKeySet(keys).GetSigningKeys()])
            : throw new InvalidOperationException("Pocket ID's published settings cannot be used.");
    }

    private sealed record KeyRequest(string IssuerUrl, DateTimeOffset StartedAt, Task<IssuerKeys> Keys);

    private sealed record IssuerKeys(string Issuer, IReadOnlyList<SecurityKey> Keys)
    {
        public bool Has(string keyId) => Keys.Any(k => k.KeyId == keyId);
    }
}
