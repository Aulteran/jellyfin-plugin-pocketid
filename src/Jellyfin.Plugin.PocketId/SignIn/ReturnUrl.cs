using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>Where to go after signing in. Only pages of Jellyfin's own web client are possible.</summary>
public static class ReturnUrl
{
    private const int MaxLength = 1024;

    /// <summary>Turns a requested path into a full address, or into the home page if it is not allowed.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="requested">A path below the public URL, such as <c>/web/#/details?id=1</c>.</param>
    /// <returns>An address that starts with the public URL and <c>/web/</c>.</returns>
    public static string Create(PocketIdSettings settings, string? requested)
    {
        var home = settings.PublicUrl + "/web/";
        if (requested is null || requested.Length > MaxLength || !requested.StartsWith("/web/", StringComparison.Ordinal)
            || requested.Any(c => c == '\\' || char.IsControl(c) || !char.IsAscii(c))
            || !Uri.TryCreate(settings.PublicUrl + requested, UriKind.Absolute, out var uri))
        {
            return home;
        }

        // Compared after dots in the path have been resolved and characters encoded. It has to fit into a cookie.
        return uri.AbsoluteUri.StartsWith(home, StringComparison.Ordinal)
            && uri.AbsoluteUri.Length <= settings.PublicUrl.Length + MaxLength ? uri.AbsoluteUri : home;
    }
}
