using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>The cookies that tie a sign-in to one browser. Their values are random and mean nothing else.</summary>
public static class BrowserCookies
{
    /// <summary>Ties a sign-in, and later its ticket, to the browser.</summary>
    public const string SignIn = "PocketId";

    /// <summary>Carries a request to link.</summary>
    public const string Link = "PocketIdLink";

    /// <summary>Sets a cookie to a new random value.</summary>
    /// <param name="response">The response.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cookie">The cookie.</param>
    /// <param name="mode">
    /// Lax for the way back from Pocket ID, which is another site; Strict for everything else.
    /// </param>
    /// <param name="lifetime">How long the browser keeps it.</param>
    /// <returns>The value.</returns>
    public static string Set(
        HttpResponse response, PocketIdSettings settings, string cookie, SameSiteMode mode, TimeSpan lifetime)
    {
        var value = Secrets.New();
        response.Cookies.Append(Name(settings, cookie), value, Options(settings, mode, lifetime));
        return value;
    }

    /// <summary>Reads a cookie.</summary>
    /// <param name="request">The request.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cookie">The cookie.</param>
    /// <returns>The value, or null.</returns>
    public static string? Get(HttpRequest request, PocketIdSettings settings, string cookie) =>
        request.Cookies[Name(settings, cookie)];

    /// <summary>Removes a cookie.</summary>
    /// <param name="response">The response.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="cookie">The cookie.</param>
    public static void Delete(HttpResponse response, PocketIdSettings settings, string cookie) =>
        response.Cookies.Append(Name(settings, cookie), string.Empty, Options(settings, SameSiteMode.Strict, TimeSpan.Zero));

    // Browsers accept a __Host- cookie only over HTTPS, for this exact host and for the path "/". So
    // another site on the same domain cannot plant one.
    private static string Name(PocketIdSettings settings, string cookie) => settings.IsHttps ? "__Host-" + cookie : cookie;

    private static CookieOptions Options(PocketIdSettings settings, SameSiteMode mode, TimeSpan lifetime) => new()
    {
        HttpOnly = true,
        Secure = settings.IsHttps,
        SameSite = mode,
        Path = "/",
        MaxAge = lifetime,
        IsEssential = true,
    };
}
