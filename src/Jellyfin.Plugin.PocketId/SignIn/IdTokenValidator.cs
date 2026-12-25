using System.Security.Claims;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Results;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>
/// Checks signature, algorithm, type, issuer, audience and lifetime of an ID token. OidcClient checks
/// none of the signature by itself. The nonce is compared in <see cref="PocketIdClient"/>.
/// </summary>
/// <param name="reload">Loads Pocket ID's published settings and keys again.</param>
public sealed class IdTokenValidator(Func<Task<ProviderInformation>> reload) : IIdentityTokenValidator
{
    private const string WrongSignature = "invalid_signature";

    /// <summary>
    /// Pocket ID lets every client choose its algorithm. These are all public-key algorithms that the
    /// validation library supports. It cannot check EdDSA. Never add a symmetric one or "none".
    /// </summary>
    internal static readonly string[] Algorithms =
    [
        SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512,
    ];

    /// <summary>Gets every error this class returns. They are safe to log.</summary>
    internal static IReadOnlyList<string> Errors { get; } =
    [
        "id_token_malformed", "id_token_algorithm_not_supported", "id_token_wrong_issuer", "id_token_wrong_audience",
        "id_token_expired", "id_token_wrong_type", WrongSignature, "id_token_invalid",
    ];

    /// <inheritdoc />
    public async Task<IdentityTokenValidationResult> ValidateAsync(
        string identityToken, OidcClientOptions options, CancellationToken cancellationToken = default)
    {
        var result = await CheckAsync(identityToken, options.ProviderInformation, options.ClientId).ConfigureAwait(false);

        // Pocket ID can have a new key since its keys were loaded. The token came from Pocket ID itself, so nobody else can cause this.
        return result.Error == WrongSignature
            ? await CheckAsync(identityToken, await reload().ConfigureAwait(false), options.ClientId).ConfigureAwait(false)
            : result;
    }

    private static async Task<IdentityTokenValidationResult> CheckAsync(string identityToken, ProviderInformation provider, string clientId)
    {
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        if (!handler.CanReadToken(identityToken))
        {
            return Fail("id_token_malformed");
        }

        JsonWebToken untrusted;
        try
        {
            untrusted = handler.ReadJsonWebToken(identityToken);
        }
        catch (Exception exception) when (exception is ArgumentException or SecurityTokenException)
        {
            return Fail("id_token_malformed");
        }

        if (!Algorithms.Contains(untrusted.Alg, StringComparer.Ordinal))
        {
            return Fail("id_token_algorithm_not_supported");
        }

        var result = await handler.ValidateTokenAsync(identityToken, new TokenValidationParameters
        {
            ValidIssuer = provider.IssuerName,
            ValidAudience = clientId,
            IssuerSigningKeys = new JsonWebKeySet(provider.KeySet.RawData!).GetSigningKeys(),
            ValidAlgorithms = Algorithms,
            ValidTypes = ["JWT"],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        }).ConfigureAwait(false);
        if (!result.IsValid)
        {
            return Fail(result.Exception switch
            {
                SecurityTokenSignatureKeyNotFoundException => WrongSignature,
                SecurityTokenInvalidSignatureException => WrongSignature,
                SecurityTokenInvalidIssuerException => "id_token_wrong_issuer",
                SecurityTokenInvalidAudienceException => "id_token_wrong_audience",
                SecurityTokenInvalidLifetimeException or SecurityTokenExpiredException
                    or SecurityTokenNotYetValidException or SecurityTokenNoExpirationException => "id_token_expired",
                SecurityTokenInvalidTypeException => "id_token_wrong_type",
                _ => "id_token_invalid",
            });
        }

        // A token for several audiences must say that it was made for this client.
        var token = (JsonWebToken)result.SecurityToken;
        var party = token.TryGetClaim("azp", out var azp) ? azp.Value : null;
        if (party is null ? token.Audiences.Count() != 1 : party != clientId)
        {
            return Fail("id_token_wrong_audience");
        }

        return new IdentityTokenValidationResult
        {
            User = new ClaimsPrincipal(result.ClaimsIdentity),
            SignatureAlgorithm = token.Alg,
        };
    }

    private static IdentityTokenValidationResult Fail(string error) => new() { Error = error };
}
