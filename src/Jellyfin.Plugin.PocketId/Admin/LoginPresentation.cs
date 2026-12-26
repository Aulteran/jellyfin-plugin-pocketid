using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Admin;

public sealed partial class LoginButton
{
    // Jellyfin sanitizes the login disclaimer. This uses ordinary HTML and CSS without inline scripts.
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

    private const string PresentationStart = "<div class=\"pocketid-password-help\"><style>@import url(\"";
    private const string PresentationEnd = "\");</style><label class=\"pocketid-admin-login-label\" hidden><input type=\"checkbox\" id=\"pocketid-admin-login\"><span class=\"pocketid-admin-open\">Admin Login</span><span class=\"pocketid-admin-back\">Back to sign in</span></label></div>";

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

    /// <summary>Updates only the plugin's unmodified presentation block, retaining the administrator's text.</summary>
    /// <param name="publicUrl">The public Jellyfin URL, or null to remove the block.</param>
    /// <returns>False if somebody edited the block by hand.</returns>
    public bool SetPasswordPresentation(string? publicUrl)
    {
        lock (_lock)
        {
            var old = server.GetLoginText() ?? string.Empty;
            var match = PresentationPattern().Match(old);
            var rest = match.Success ? old.Remove(match.Index, match.Length) : old;
            if (rest.Contains("pocketid-password-help", StringComparison.OrdinalIgnoreCase)
                || rest.Contains("pocketid-admin-login", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // URL settings are validated as HTTP(S) addresses. Escape characters significant in CSS and HTML.
            var block = publicUrl is null ? string.Empty : PresentationStart
                + (publicUrl + "/PocketId/login.css").Replace("\\", "%5C", StringComparison.Ordinal)
                    .Replace("\"", "%22", StringComparison.Ordinal).Replace("<", "%3C", StringComparison.Ordinal)
                + PresentationEnd;
            var next = match.Success
                ? (block.Length == 0 ? rest : old[..match.Index] + block + match.Groups["end"].Value + old[(match.Index + match.Length)..])
                : block.Length == 0 ? old : old.Length == 0 ? block : block + "\n\n" + old;
            if (next != old)
            {
                server.SetLoginText(next.Length == 0 ? null : next);
            }

            return true;
        }
    }

    [GeneratedRegex("""<div class="pocketid-password-help"><style>@import url\("[^"<>]*"\);</style><label class="pocketid-admin-login-label" hidden><input type="checkbox" id="pocketid-admin-login"><span class="pocketid-admin-open">Admin Login</span><span class="pocketid-admin-back">Back to sign in</span></label></div>(?<end>(?:\r?\n){0,2})""")]
    private static partial Regex PresentationPattern();
}
