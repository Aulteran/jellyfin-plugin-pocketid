namespace Jellyfin.Plugin.PocketId.Testing;

/// <summary>One thing that can be wrong with a token from <see cref="FakeOidcIssuer"/>.</summary>
public enum TokenFlaw
{
    /// <summary>A good token.</summary>
    None,

    /// <summary>The <c>iss</c> claim names another issuer.</summary>
    WrongIssuer,

    /// <summary>The <c>aud</c> claim names another client.</summary>
    WrongAudience,

    /// <summary>Signed by a key that is not published, but with the published key's ID.</summary>
    WrongSignature,

    /// <summary>Not signed at all (<c>alg: none</c>).</summary>
    NoSignature,

    /// <summary>Expired an hour ago.</summary>
    Expired,

    /// <summary>The <c>typ</c> header belongs to another kind of token.</summary>
    WrongType,

    /// <summary>The <c>nonce</c> claim is not the one that was asked for (ID tokens only).</summary>
    WrongNonce,

    /// <summary>There is no <c>nonce</c> claim (ID tokens only).</summary>
    MissingNonce,

    /// <summary>There is no <c>sub</c> claim.</summary>
    MissingSubject,

    /// <summary>There is no <c>exp</c> claim.</summary>
    MissingExpiry,

    /// <summary>Signed with HS256 and the client secret, which OpenID Connect allows and the plugin must not.</summary>
    ClientSecretSignature,

    /// <summary>Signed with HS256 and the published key as the secret: the classic algorithm confusion.</summary>
    PublicKeyAsSecret,

    /// <summary>The header names EdDSA, which Pocket ID offers and the validation library cannot check.</summary>
    UnsupportedAlgorithm,

    /// <summary>The payload was changed after signing.</summary>
    ChangedPayload,

    /// <summary>The token is for this client and another one, and does not say for which it was made.</summary>
    SeveralAudiences,

    /// <summary>The token is for this client, but was made for another one (<c>azp</c>).</summary>
    OtherAuthorizedParty,

    /// <summary>The token response has no ID token.</summary>
    NoIdToken,

    /// <summary>The header names a key that is not published (logout tokens only).</summary>
    UnknownKey,

    /// <summary>The header does not name the key (logout tokens only).</summary>
    NoKeyId,
}
