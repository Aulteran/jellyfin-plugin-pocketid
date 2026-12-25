using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Jellyfin.Plugin.PocketId.Testing;

/// <summary>
/// A small OpenID Connect issuer on a random localhost port that can produce bad tokens on request,
/// which a real Pocket ID never does. It signs in <see cref="Subject"/> without asking anyone.
/// </summary>
public sealed class FakeOidcIssuer : IAsyncDisposable
{
    /// <summary>The event that marks a back-channel logout token.</summary>
    public const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, PendingCode> _codes = new();
    private AsymmetricAlgorithm _key = RSA.Create(2048);
    private string _algorithm = SecurityAlgorithms.RsaSha256;
    private string _keyId = NewId();
    private int _discoveryRequests;
    private int _keyRequests;
    private int _failedRequests;

    private FakeOidcIssuer(WebApplication app) => _app = app;

    /// <summary>Gets the issuer address.</summary>
    public string Issuer { get; private set; } = string.Empty;

    /// <summary>Gets the only client the issuer knows.</summary>
    public string ClientId { get; } = "fake-client";

    /// <summary>Gets the client's secret, new for every instance.</summary>
    public string ClientSecret { get; } = NewId();

    /// <summary>Gets or sets the user that the next sign-in returns.</summary>
    public string Subject { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Gets or sets the <c>preferred_username</c> claim, or null to leave it out.</summary>
    public string? Username { get; set; } = "example-user";

    /// <summary>Gets or sets the <c>groups</c> claim, or null to leave it out.</summary>
    public object? Groups { get; set; }

    /// <summary>Gets or sets the <c>sid</c> claim, or null to leave it out.</summary>
    public string? SessionId { get; set; }

    /// <summary>Gets or sets the <c>picture</c> claim, or null to leave it out.</summary>
    public string? Picture { get; set; }

    /// <summary>Gets or sets the answer to a request for a picture. Without one it is 404.</summary>
    public Func<HttpContext, Task>? PictureAnswer { get; set; }

    /// <summary>Gets the addresses, with the query, of the requests that are not for signing in.</summary>
    public ConcurrentQueue<string> OtherRequests { get; } = new();

    /// <summary>Gets or sets the error that the next sign-in returns instead of a code.</summary>
    public string? AuthorizeError { get; set; }

    /// <summary>Gets or sets the <c>iss</c> parameter of the callback, or null to leave it out.</summary>
    public string? CallbackIssuer { get; set; }

    /// <summary>Gets the number of times the discovery document was asked for.</summary>
    public int DiscoveryRequests => _discoveryRequests;

    /// <summary>Gets the number of times the keys were asked for.</summary>
    public int KeyRequests => _keyRequests;

    /// <summary>Gets the number of requests while it was down.</summary>
    public int FailedRequests => _failedRequests;

    /// <summary>Gets or sets a value indicating whether every request gets an error.</summary>
    public bool IsDown { get; set; }

    /// <summary>Gets the ID tokens that were handed out.</summary>
    public ConcurrentQueue<string> IdTokens { get; } = new();

    /// <summary>Gets or sets the signing algorithm. Setting it makes a new key.</summary>
    public string Algorithm
    {
        get => _algorithm;
        set
        {
            _algorithm = value;
            RotateKey();
        }
    }

    /// <summary>Gets or sets what is wrong with the ID tokens returned by the token endpoint.</summary>
    public TokenFlaw IdTokenFlaw { get; set; }

    /// <summary>Gets the published keys as JSON.</summary>
    public string Jwks
    {
        get
        {
            string key;
            if (_key is ECDsa ec)
            {
                var point = ec.ExportParameters(false);
                key = $"""
                    "kty":"EC","crv":"P-{ec.KeySize}","x":"{Base64UrlEncoder.Encode(point.Q.X)}","y":"{Base64UrlEncoder.Encode(point.Q.Y)}"
                    """;
            }
            else
            {
                var rsa = ((RSA)_key).ExportParameters(false);
                key = $"""
                    "kty":"RSA","n":"{Base64UrlEncoder.Encode(rsa.Modulus)}","e":"{Base64UrlEncoder.Encode(rsa.Exponent)}"
                    """;
            }

            return $$"""
                {"keys":[{"use":"sig","alg":"{{_algorithm}}","kid":"{{_keyId}}",{{key}}}]}
                """;
        }
    }

    /// <summary>Starts an issuer.</summary>
    /// <returns>The running issuer.</returns>
    public static async Task<FakeOidcIssuer> StartAsync()
    {
        FakeOidcIssuer issuer = null!;
        var address = await LocalPort.StartAsync(async url =>
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls(url);
            issuer = new FakeOidcIssuer(builder.Build());
            issuer.MapEndpoints();
            await issuer._app.StartAsync();
        });
        issuer.Issuer = address;
        return issuer;
    }

    /// <summary>Replaces the signing key, as a real issuer does now and then.</summary>
    public void RotateKey()
    {
        _key.Dispose();
        _key = NewKey();
        _keyId = NewId();
    }

    /// <summary>Creates an ID token.</summary>
    /// <param name="nonce">The nonce of the sign-in request.</param>
    /// <param name="flaw">What should be wrong with it.</param>
    /// <returns>The compact token.</returns>
    public string CreateIdToken(string? nonce = null, TokenFlaw flaw = TokenFlaw.None)
    {
        var claims = new Dictionary<string, object>();
        foreach (var (name, value) in new[] { ("preferred_username", Username), ("groups", Groups), ("sid", (object?)SessionId), ("picture", Picture) })
        {
            if (value is not null)
            {
                claims[name] = value;
            }
        }

        if (nonce is not null && flaw != TokenFlaw.MissingNonce)
        {
            claims["nonce"] = flaw == TokenFlaw.WrongNonce ? NewId() : nonce;
        }

        return CreateToken("JWT", claims, TimeSpan.FromHours(1), flaw);
    }

    /// <summary>Creates a back-channel logout token like Pocket ID's.</summary>
    /// <param name="sessionId">The Pocket ID session that ended, or null when all of the person's did.</param>
    /// <param name="flaw">What should be wrong with it.</param>
    /// <param name="change">Changes the claims before they are signed. Null removes a claim.</param>
    /// <returns>The compact token.</returns>
    public string CreateLogoutToken(
        string? sessionId = null, TokenFlaw flaw = TokenFlaw.None, Action<Dictionary<string, object?>>? change = null)
    {
        var issued = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (flaw == TokenFlaw.Expired ? 3600 : 0);
        var claims = new Dictionary<string, object?>
        {
            ["aud"] = new[] { ClientId },
            ["events"] = new Dictionary<string, object> { [LogoutEvent] = new Dictionary<string, object>() },
            ["exp"] = issued + 120,
            ["iat"] = issued,
            ["iss"] = Issuer,
            ["jti"] = Guid.NewGuid().ToString(),
            ["sub"] = Subject,
        };
        if (sessionId is not null)
        {
            claims["sid"] = sessionId;
        }

        switch (flaw)
        {
            case TokenFlaw.WrongIssuer:
                claims["iss"] = "http://localhost:1/other-issuer";
                break;
            case TokenFlaw.WrongAudience:
                claims["aud"] = "other-client";
                break;
            case TokenFlaw.SeveralAudiences:
                claims["aud"] = new[] { ClientId, "other-client" };
                break;
            case TokenFlaw.MissingSubject:
                claims["sub"] = null;
                break;
            case TokenFlaw.MissingExpiry:
                claims["exp"] = null;
                break;
        }

        change?.Invoke(claims);
        return Sign("logout+jwt", claims.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => c.Value), flaw);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _key.Dispose();
    }

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private AsymmetricAlgorithm NewKey() => _algorithm switch
    {
        SecurityAlgorithms.EcdsaSha256 => ECDsa.Create(ECCurve.NamedCurves.nistP256),
        SecurityAlgorithms.EcdsaSha384 => ECDsa.Create(ECCurve.NamedCurves.nistP384),
        SecurityAlgorithms.EcdsaSha512 => ECDsa.Create(ECCurve.NamedCurves.nistP521),
        _ => RSA.Create(2048),
    };

    private string CreateToken(string type, Dictionary<string, object> claims, TimeSpan lifetime, TokenFlaw flaw)
    {
        if (flaw != TokenFlaw.MissingSubject)
        {
            claims["sub"] = Subject;
        }

        if (flaw == TokenFlaw.OtherAuthorizedParty)
        {
            claims["azp"] = "other-client";
        }

        var issued = DateTimeOffset.UtcNow - (flaw == TokenFlaw.Expired ? TimeSpan.FromHours(1) + lifetime : TimeSpan.Zero);
        var content = claims.ToDictionary(c => c.Key, c => (object?)c.Value);
        content["iss"] = flaw == TokenFlaw.WrongIssuer ? "http://localhost:1/other-issuer" : Issuer;
        content["aud"] = flaw switch
        {
            TokenFlaw.WrongAudience => "other-client",
            TokenFlaw.SeveralAudiences => new[] { ClientId, "other-client" },
            _ => ClientId,
        };
        content["iat"] = content["nbf"] = issued.ToUnixTimeSeconds();
        if (flaw != TokenFlaw.MissingExpiry)
        {
            content["exp"] = (issued + lifetime).ToUnixTimeSeconds();
        }

        return Sign(type, content, flaw);
    }

    private string Sign(string type, Dictionary<string, object?> claims, TokenFlaw flaw)
    {
        using var strangerKey = NewKey();
        SecurityKey key = (flaw == TokenFlaw.WrongSignature ? strangerKey : _key) switch
        {
            ECDsa ec => new ECDsaSecurityKey(ec),
            var rsa => new RsaSecurityKey((RSA)rsa),
        };
        var algorithm = _algorithm;
        if (flaw is TokenFlaw.ClientSecretSignature or TokenFlaw.PublicKeyAsSecret)
        {
            key = new SymmetricSecurityKey(flaw == TokenFlaw.ClientSecretSignature
                ? Encoding.UTF8.GetBytes(ClientSecret)
                : _key.ExportSubjectPublicKeyInfo());
            algorithm = SecurityAlgorithms.HmacSha256;
        }

        key.KeyId = flaw switch
        {
            TokenFlaw.UnknownKey => NewId(),
            TokenFlaw.NoKeyId => null,
            _ => _keyId,
        };
        // The default factory would cache the key after it has been disposed.
        key.CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false };
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
        var header = new Dictionary<string, object> { ["typ"] = flaw == TokenFlaw.WrongType ? "other+jwt" : type };
        var payload = System.Text.Json.JsonSerializer.Serialize(claims);
        var token = flaw == TokenFlaw.NoSignature
            ? $"{Base64UrlEncoder.Encode($$"""{"alg":"none","typ":"{{type}}","kid":"{{_keyId}}"}""")}.{Base64UrlEncoder.Encode(payload)}."
            : handler.CreateToken(payload, new SigningCredentials(key, algorithm), header);
        var parts = token.Split('.');
        if (flaw == TokenFlaw.UnsupportedAlgorithm)
        {
            parts[0] = Base64UrlEncoder.Encode($$"""{"alg":"EdDSA","kid":"{{_keyId}}","typ":"{{type}}"}""");
        }
        else if (flaw == TokenFlaw.ChangedPayload)
        {
            parts[1] = Base64UrlEncoder.Encode(
                Base64UrlEncoder.Decode(parts[1]).Replace(Subject, Guid.NewGuid().ToString(), StringComparison.Ordinal));
        }

        return string.Join('.', parts);
    }

    private void MapEndpoints()
    {
        _app.Use((context, next) =>
        {
            if (!IsDown)
            {
                return next(context);
            }

            Interlocked.Increment(ref _failedRequests);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        });
        _app.MapGet("/.well-known/openid-configuration", () => Discovery());
        _app.MapGet("/jwks", () =>
        {
            Interlocked.Increment(ref _keyRequests);
            return Results.Text(Jwks, "application/json");
        });
        _app.MapGet("/authorize", Authorize);
        _app.MapPost("/token", ExchangeCodeAsync);
        _app.MapFallback("{**path}", context =>
        {
            OtherRequests.Enqueue(context.Request.Path + context.Request.QueryString);
            if (PictureAnswer is not null)
            {
                return PictureAnswer(context);
            }

            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
    }

    private IResult Discovery()
    {
        Interlocked.Increment(ref _discoveryRequests);
        return Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = Issuer,
            ["authorization_endpoint"] = $"{Issuer}/authorize",
            ["token_endpoint"] = $"{Issuer}/token",
            ["jwks_uri"] = $"{Issuer}/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { _algorithm },
            ["code_challenge_methods_supported"] = new[] { "S256" },
        });
    }

    private IResult Authorize(HttpRequest request)
    {
        var query = request.Query;
        if (query["client_id"] != ClientId || query["response_type"] != "code"
            || query["code_challenge_method"] != "S256"
            || !Uri.TryCreate(query["redirect_uri"], UriKind.Absolute, out var redirect) || !redirect.IsLoopback)
        {
            return Results.BadRequest("invalid_request");
        }

        var answer = new Dictionary<string, string?> { ["state"] = query["state"], ["iss"] = CallbackIssuer };
        if (AuthorizeError is not null)
        {
            answer["error"] = AuthorizeError;
        }
        else
        {
            var code = NewId();
            _codes[code] = new PendingCode(query["redirect_uri"]!, query["code_challenge"]!, query["nonce"]);
            answer["code"] = code;
        }

        return Results.Redirect(QueryHelpers.AddQueryString(query["redirect_uri"]!, answer));
    }

    private async Task<IResult> ExchangeCodeAsync(HttpRequest request)
    {
        var form = await request.ReadFormAsync();
        if (form["client_id"] != ClientId || form["client_secret"] != ClientSecret)
        {
            return Error("invalid_client");
        }

        // A code works once, for the same address, and only with the PKCE verifier.
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString())));
        if (!_codes.TryRemove(form["code"].ToString(), out var pending)
            || pending.RedirectUri != form["redirect_uri"] || pending.Challenge != challenge)
        {
            return Error("invalid_grant");
        }

        var response = new Dictionary<string, object>
        {
            ["access_token"] = NewId(),
            ["token_type"] = "Bearer",
            ["expires_in"] = 3600,
        };
        if (IdTokenFlaw != TokenFlaw.NoIdToken)
        {
            var token = CreateIdToken(pending.Nonce, IdTokenFlaw);
            IdTokens.Enqueue(token);
            response["id_token"] = token;
        }

        return Results.Json(response);

        static IResult Error(string error) =>
            Results.Json(new Dictionary<string, string> { ["error"] = error }, statusCode: 400);
    }

    private sealed record PendingCode(string RedirectUri, string Challenge, string? Nonce);
}
