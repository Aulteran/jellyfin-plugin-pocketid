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

    /// <summary>There is no <c>sub</c> claim.</summary>
    MissingSubject,
}
