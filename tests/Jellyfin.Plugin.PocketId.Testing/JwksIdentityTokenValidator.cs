using System.Security.Claims;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Results;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.Testing;

/// <summary>
/// Joins OidcClient to Microsoft.IdentityModel. Used by the tests and compiled into the probe plugin
/// to prove that the two libraries work together. It is a test helper, not the plugin's validator:
/// it does not check the nonce.
/// </summary>
public sealed class JwksIdentityTokenValidator : IIdentityTokenValidator
{
    /// <inheritdoc />
    public async Task<IdentityTokenValidationResult> ValidateAsync(
        string identityToken, OidcClientOptions options, CancellationToken cancellationToken = default)
    {
        var provider = options.ProviderInformation;
        var result = await ValidateAsync(
            identityToken, provider.IssuerName, options.ClientId, provider.KeySet.RawData!, "JWT");
        if (!result.IsValid)
        {
            // OidcClient fetches the keys again and retries once when it sees this exact text.
            var badSignature = result.Exception is SecurityTokenSignatureKeyNotFoundException;
            return new IdentityTokenValidationResult
            {
                Error = badSignature ? "invalid_signature" : result.Exception.GetType().Name,
            };
        }

        return new IdentityTokenValidationResult
        {
            User = new ClaimsPrincipal(result.ClaimsIdentity),
            SignatureAlgorithm = ((JsonWebToken)result.SecurityToken).Alg,
        };
    }

    /// <summary>Checks signature, algorithm, type, issuer, audience and lifetime.</summary>
    /// <param name="token">The compact token.</param>
    /// <param name="issuer">The only accepted issuer.</param>
    /// <param name="audience">The only accepted audience.</param>
    /// <param name="jwks">The issuer's key set as JSON.</param>
    /// <param name="type">The accepted <c>typ</c> header.</param>
    /// <returns>The library's own result.</returns>
    public static Task<TokenValidationResult> ValidateAsync(
        string token, string issuer, string audience, string jwks, string type) =>
        new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = audience,
            IssuerSigningKeys = new JsonWebKeySet(jwks).GetSigningKeys(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidTypes = [type],
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        });
}
