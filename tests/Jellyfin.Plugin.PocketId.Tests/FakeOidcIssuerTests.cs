using System.Security.Cryptography;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Jellyfin.Plugin.PocketId.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>Shows that the fake issuer's bad tokens are bad for the stated reason, using the real libraries.</summary>
public sealed class FakeOidcIssuerTests : IAsyncLifetime, IDisposable
{
    private readonly HttpClient _browser = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private FakeOidcIssuer _issuer = null!;

    public async Task InitializeAsync() => _issuer = await FakeOidcIssuer.StartAsync();

    public Task DisposeAsync() => _issuer.DisposeAsync().AsTask();

    public void Dispose() => _browser.Dispose();

    [Fact]
    public async Task A_good_sign_in_succeeds()
    {
        var result = await SignInAsync(CreateClient());
        Assert.False(result.IsError, result.Error);
        Assert.Equal(_issuer.Subject, result.User.FindFirst("sub")!.Value);
    }

    [Theory]
    [InlineData(TokenFlaw.WrongIssuer, nameof(SecurityTokenInvalidIssuerException))]
    [InlineData(TokenFlaw.WrongAudience, nameof(SecurityTokenInvalidAudienceException))]
    [InlineData(TokenFlaw.WrongSignature, nameof(SecurityTokenInvalidSignatureException))]
    [InlineData(TokenFlaw.NoSignature, nameof(SecurityTokenInvalidSignatureException))]
    [InlineData(TokenFlaw.Expired, nameof(SecurityTokenExpiredException))]
    [InlineData(TokenFlaw.WrongType, nameof(SecurityTokenInvalidTypeException))]
    public async Task Each_flaw_is_refused_for_its_own_reason(TokenFlaw flaw, string reason)
    {
        _issuer.IdTokenFlaw = flaw;
        var result = await SignInAsync(CreateClient());
        Assert.True(result.IsError);
        Assert.Contains(reason, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_signing_key_is_fetched_when_needed()
    {
        var client = CreateClient();
        var state = await client.PrepareLoginAsync();
        _issuer.RotateKey();
        var result = await client.ProcessResponseAsync(await AuthorizeAsync(state), state);
        Assert.False(result.IsError, result.Error);
    }

    [Fact]
    public async Task OidcClient_alone_does_not_check_signatures()
    {
        // A warning for the sign-in code: without our own validator a forged token is accepted.
        _issuer.IdTokenFlaw = TokenFlaw.WrongSignature;
        var result = await SignInAsync(CreateClient(validate: false));
        Assert.False(result.IsError);
    }

    [Fact]
    public async Task OidcClient_does_not_check_the_nonce()
    {
        // Another warning: the plugin has to send a nonce and compare it itself.
        _issuer.IdTokenFlaw = TokenFlaw.WrongNonce;
        var nonce = Guid.NewGuid().ToString();
        var result = await SignInAsync(CreateClient(), new Parameters { { "nonce", nonce } });
        Assert.False(result.IsError, result.Error);
        Assert.NotEqual(nonce, new JsonWebToken(result.IdentityToken).GetClaim("nonce").Value);
    }

    [Fact]
    public async Task The_nonce_is_returned_unchanged_in_a_good_token()
    {
        var nonce = Guid.NewGuid().ToString();
        var result = await SignInAsync(CreateClient(), new Parameters { { "nonce", nonce } });
        Assert.Equal(nonce, new JsonWebToken(result.IdentityToken).GetClaim("nonce").Value);
    }

    [Fact]
    public async Task A_code_works_once_and_only_with_its_PKCE_verifier()
    {
        var client = CreateClient();
        var state = await client.PrepareLoginAsync();
        var answer = await AuthorizeAsync(state);
        Assert.False((await client.ProcessResponseAsync(answer, state)).IsError);
        Assert.Contains("invalid_grant", (await client.ProcessResponseAsync(answer, state)).Error, StringComparison.Ordinal);

        var other = await client.PrepareLoginAsync();
        answer = await AuthorizeAsync(other);
        other.CodeVerifier = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Assert.Contains("invalid_grant", (await client.ProcessResponseAsync(answer, other)).Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TokenFlaw.None, true)]
    [InlineData(TokenFlaw.WrongIssuer, false)]
    [InlineData(TokenFlaw.WrongAudience, false)]
    [InlineData(TokenFlaw.WrongSignature, false)]
    [InlineData(TokenFlaw.NoSignature, false)]
    [InlineData(TokenFlaw.Expired, false)]
    [InlineData(TokenFlaw.WrongType, false)]
    public async Task Logout_tokens_can_be_good_or_bad(TokenFlaw flaw, bool valid)
    {
        var result = await ValidateLogoutAsync(_issuer.CreateLogoutToken("session", flaw));
        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public async Task An_ID_token_is_not_accepted_as_a_logout_token() =>
        Assert.IsType<SecurityTokenInvalidTypeException>((await ValidateLogoutAsync(_issuer.CreateIdToken())).Exception);

    [Fact]
    public void Tokens_can_lack_the_claims_that_the_plugin_must_require()
    {
        Assert.False(new JsonWebToken(_issuer.CreateIdToken(flaw: TokenFlaw.MissingSubject)).TryGetClaim("sub", out _));
        Assert.False(new JsonWebToken(_issuer.CreateLogoutToken()).TryGetClaim("sid", out _));
        Assert.False(new JsonWebToken(_issuer.CreateLogoutToken(change: c => c["events"] = null)).TryGetClaim("events", out _));
    }

    private Task<TokenValidationResult> ValidateLogoutAsync(string token) =>
        JwksIdentityTokenValidator.ValidateAsync(token, _issuer.Issuer, _issuer.ClientId, _issuer.Jwks, "logout+jwt");

    private OidcClient CreateClient(bool validate = true) => new(new OidcClientOptions
    {
        Authority = _issuer.Issuer,
        ClientId = _issuer.ClientId,
        ClientSecret = _issuer.ClientSecret,
        RedirectUri = "http://localhost:1/callback",
        Scope = "openid",
        LoadProfile = false,
        IdentityTokenValidator = validate ? new JwksIdentityTokenValidator() : null,
    });

    private async Task<LoginResult> SignInAsync(OidcClient client, Parameters? parameters = null)
    {
        var state = await client.PrepareLoginAsync(parameters);
        Assert.False(state.IsError, state.Error);
        return await client.ProcessResponseAsync(await AuthorizeAsync(state), state);
    }

    private async Task<string> AuthorizeAsync(AuthorizeState state)
    {
        using var response = await _browser.GetAsync(new Uri(state.StartUrl));
        return response.Headers.Location!.Query;
    }
}
