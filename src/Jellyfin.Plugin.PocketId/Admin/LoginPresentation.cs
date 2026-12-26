using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Admin;

public sealed partial class LoginButton
{
    // Jellyfin sanitizes the login disclaimer. Load the stylesheet through its Custom CSS setting.
    // If the stylesheet cannot load, or the browser lacks :has() or CSS nesting, the hidden checkbox
    // stays hidden and Jellyfin's normal form remains usable.
    internal const string PresentationStyles = """
        @supports selector(:has(*)) and selector(&) {
        #loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login) {
            /* One column. The wrappers step aside, so that Jellyfin's buttons and the plugin's share it. */
            & .visualLoginForm, & .btnManual, & .manualLoginForm .btnCancel { display: none !important; }
            & .loginDisclaimerContainer, & .loginDisclaimer { display: contents; }
            & .readOnlyContent {
                display: flex; flex-direction: column; justify-content: center; gap: .75em;
                box-sizing: border-box; width: 100%; max-width: 21em; min-height: 65vh; margin: 0 auto !important; text-align: center;
            }
            /* Negative orders: everything else, bare text included (no selector reaches it), keeps order 0 and comes last. */
            & .readOnlyContent > *, & .loginDisclaimer > * { margin: 0; text-align: center; }
            & .loginDisclaimer > :is(ul, ol) { margin-inline: auto; }
            & .loginDisclaimer > .pocketid-button { order: -4; }
            & .readOnlyContent > .btnQuick { order: -3; }
            & .readOnlyContent > .btnSelectServer { order: -2; }
            & .loginDisclaimer > .pocketid-password-help { order: -1; }

            /* The same shape for every button. */
            & .emby-button.block { margin: 0; padding: .95em 1em; border-radius: .6em; line-height: 1.2; }
            & .readOnlyContent > .emby-button:not(:hover, :focus) { background: rgba(128, 128, 128, .28); }
            & .emby-button.block:focus-visible { outline: 2px solid currentColor !important; outline-offset: 3px; }

            /* Admin Login: a quiet link. The hidden checkbox remembers whether the window is open. */
            & .pocketid-admin-login-label[hidden] { display: inline-block !important; cursor: pointer; }
            & #pocketid-admin-login { position: absolute; width: 1px; height: 1px; margin: 0; opacity: 0; }
            & .pocketid-admin-open { display: inline-block; padding: .6em 1em; border-radius: .6em; font-size: .9em; opacity: .75; }
            & .pocketid-admin-open:hover { opacity: 1; text-decoration: underline; }
            & #pocketid-admin-login:focus-visible + .pocketid-admin-open { outline: 2px solid currentColor; opacity: 1; }
            & .pocketid-admin-back { display: none; }

            &:not(:has(#pocketid-admin-login:checked)) :is(.manualLoginForm, .btnForgotPassword) { display: none !important; }

            /* The window. Its backdrop is part of the checkbox's label, so a click outside the window closes it.
               Above the header of Jellyfin's default layout (1100), below its dialogs and messages. */
            &:has(#pocketid-admin-login:checked) {
                & .manualLoginForm {
                    display: block !important; position: fixed; inset: 0 0 6em; z-index: 1201;
                    box-sizing: border-box; width: calc(100% - 2em); max-width: 23em;
                    height: fit-content; max-height: calc(100% - 7em); margin: auto; padding: 1.5em; overflow: auto;
                    border-radius: 1em; background: var(--jf-palette-background-paper, #202020);
                    box-shadow: 0 1em 3em rgba(0, 0, 0, .5);
                }
                & .manualLoginForm .sectionTitle { margin: 0 0 1em; }
                & .manualLoginForm .inputContainer { margin-bottom: 1.2em; }
                & .pocketid-admin-back {
                    display: flex; align-items: flex-end; justify-content: center; position: fixed; inset: 0; z-index: 1200;
                    box-sizing: border-box; padding: 1.2em; background: rgba(0, 0, 0, .75); color: #fff;
                }
                & #pocketid-admin-login:focus-visible ~ .pocketid-admin-back { text-decoration: underline; }
                /* Recovery needs it. It stands between the window and the way back. */
                & .readOnlyContent > .btnForgotPassword {
                    position: fixed; inset: auto 0 3.2em; z-index: 1201; width: fit-content; margin: auto; padding: .6em 1em;
                    background: none; color: #fff; font-size: .9em; font-weight: inherit;
                }
                & .btnForgotPassword:is(:hover, :focus) { text-decoration: underline; }
                /* Behind the window, nothing can be reached with the Tab key. */
                & .readOnlyContent > .emby-button:not(.btnForgotPassword), & .loginDisclaimer > :not(.pocketid-password-help) { visibility: hidden; }
                @media (max-height: 30em) {
                    & .manualLoginForm { padding: 1em 1.5em; }
                    & .manualLoginForm .sectionTitle { display: none; }
                    & .manualLoginForm .inputContainer { margin-bottom: .5em; }
                }
            }
        }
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
