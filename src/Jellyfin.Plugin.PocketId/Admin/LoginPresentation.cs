using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Admin;

public sealed partial class LoginButton
{
    // Jellyfin sanitizes the login disclaimer. Load the stylesheet through its Custom CSS setting.
    // If the stylesheet cannot load, the hidden checkbox stays hidden and Jellyfin remains usable.
    internal const string PresentationStyles = """
        @supports selector(:has(*)) {
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) .visualLoginForm,
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) .btnManual,
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login):not(:has(#pocketid-admin-login:checked)) .btnForgotPassword,
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login):not(:has(#pocketid-admin-login:checked)) .manualLoginForm { display: none !important; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login):has(#pocketid-admin-login:checked) .manualLoginForm { display: block !important; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login):has(#pocketid-admin-login:checked) .manualLoginForm .btnCancel { display: none !important; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) .pocketid-admin-login-label[hidden] { display: block !important; cursor: pointer; margin: 1em auto; text-align: center; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) #pocketid-admin-login { position: absolute; width: 1px; height: 1px; opacity: 0; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) .pocketid-admin-login-label span { display: inline-block; padding: .65em 1.2em; border: 1px solid currentColor; border-radius: 4px; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) #pocketid-admin-login:focus-visible + span { outline: 2px solid currentColor; outline-offset: 3px; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) #pocketid-admin-login:focus-visible:checked ~ .pocketid-admin-back { outline: 2px solid currentColor; outline-offset: 3px; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) .pocketid-admin-back,
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) #pocketid-admin-login:checked + .pocketid-admin-open { display: none !important; }
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) #pocketid-admin-login:checked ~ .pocketid-admin-back { display: inline-block !important; }
        }
        """;

    private const string PresentationMarkup = """<div class="pocketid-password-help"><label class="pocketid-admin-login-label" hidden><input type="checkbox" id="pocketid-admin-login"><span class="pocketid-admin-open">Admin Login</span><span class="pocketid-admin-back">Back to sign in</span></label></div>""";
    private const string CssMarker = "Pocket ID recovery login";

    /// <summary>Updates the optional presentation without interrupting password policy changes or startup.</summary>
    /// <param name="publicUrl">The public Jellyfin URL, or null to remove the block.</param>
    /// <param name="logger">The logger.</param>
    public void TrySetPasswordPresentation(string? publicUrl, ILogger logger)
    {
        try
        {
            if (!SetPasswordPresentation(publicUrl))
            {
                Log.LoginPresentationEdited(logger);
            }
        }
        catch (Exception)
        {
            Log.LoginPresentationFailed(logger);
        }
    }

    /// <summary>Updates only the plugin's unmodified presentation blocks, retaining the administrator's branding.</summary>
    /// <param name="publicUrl">The public Jellyfin URL, or null to remove the block.</param>
    /// <returns>False if somebody edited the block by hand.</returns>
    public bool SetPasswordPresentation(string? publicUrl)
    {
        lock (_lock)
        {
            var (oldText, oldCss) = server.GetLoginBranding();
            var text = oldText ?? string.Empty;
            var css = oldCss ?? string.Empty;
            var markup = PresentationPattern().Match(text);
            var stylesheet = StylesheetPattern().Match(css);
            var restText = markup.Success ? text.Remove(markup.Index, markup.Length) : text;
            var restCss = stylesheet.Success ? css.Remove(stylesheet.Index, stylesheet.Length) : css;
            if (restText.Contains("pocketid-password-help", StringComparison.OrdinalIgnoreCase)
                || restText.Contains("pocketid-admin-login", StringComparison.OrdinalIgnoreCase)
                || restCss.Contains(CssMarker, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var nextText = ReplaceBlock(text, markup, restText, publicUrl is null ? null : PresentationMarkup);
            // An import goes before the administrator's style rules. The endpoint serves styles only
            // in global refusal mode, so the regular form also works if the plugin is disabled.
            var nextCss = ReplaceBlock(css, stylesheet, restCss, publicUrl is null ? null : CreateImport(publicUrl));
            if (nextText != text || nextCss != css)
            {
                server.SetLoginBranding(
                    nextText == text ? oldText : nextText.Length == 0 ? null : nextText,
                    nextCss == css ? oldCss : nextCss.Length == 0 ? null : nextCss);
            }

            return true;
        }
    }

    private static string CreateImport(string publicUrl)
    {
        // URL settings are validated as HTTP(S) addresses. Escape characters significant in CSS.
        var url = new Uri(publicUrl + "/PocketId/login.css").AbsoluteUri
            .Replace("\\", "%5C", StringComparison.Ordinal).Replace("\"", "%22", StringComparison.Ordinal);
        return $"/* {CssMarker} */\n@import url(\"{url}\");";
    }

    private static string ReplaceBlock(string original, Match match, string rest, string? block)
    {
        if (block is null)
        {
            return rest;
        }

        return match.Success
            ? original[..match.Index] + block + match.Groups["end"].Value + original[(match.Index + match.Length)..]
            : original.Length == 0 ? block : block + "\n\n" + original;
    }

    // Recognize the preceding release candidate's generated style element so startup can migrate it.
    [GeneratedRegex("""<div class="pocketid-password-help">(?:<style>@import url\("[^"<>]*"\);</style>)?<label class="pocketid-admin-login-label" hidden><input type="checkbox" id="pocketid-admin-login"><span class="pocketid-admin-open">Admin Login</span><span class="pocketid-admin-back">Back to sign in</span></label></div>(?<end>(?:\r?\n){0,2})""")]
    private static partial Regex PresentationPattern();

    [GeneratedRegex("""/\* Pocket ID recovery login \*/\r?\n@import url\("[^"<>]*/PocketId/login\.css"\);(?<end>(?:\r?\n){0,2})""")]
    private static partial Regex StylesheetPattern();
}
