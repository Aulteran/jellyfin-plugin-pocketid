using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PocketId.Accounts;

namespace Jellyfin.Plugin.PocketId.Admin;

/// <summary>Whether Jellyfin's login page has the button.</summary>
public enum LoginButtonState
{
    /// <summary>There is no button.</summary>
    None,

    /// <summary>The button is there and points to the public URL in the settings.</summary>
    Current,

    /// <summary>The button is there and points to another address.</summary>
    OldAddress,

    /// <summary>There is something that only a person can have written. The plugin leaves it alone.</summary>
    Edited,
}

/// <summary>Somebody changed the button by hand, so the plugin does not touch it.</summary>
public sealed class LoginButtonEditedException() : Exception("The login button was edited by hand.");

/// <summary>
/// The "Sign in with Pocket ID" button in Jellyfin's login text. Jellyfin has only one such text, for everything an
/// administrator wants to say there. So the plugin adds one line in front of it, and later changes or removes only a
/// line that is exactly as it wrote it.
/// </summary>
/// <remarks>
/// It is a form because the web client makes every link in this text open a new tab. It is one line, and the first one,
/// because the text is Markdown: whatever stands before it could turn it into something else.
/// </remarks>
/// <param name="server">Jellyfin.</param>
public sealed partial class LoginButton(IJellyfinServer server)
{
    private const string Before = "<form class=\"pocketid-button\" action=\"";
    private const string After = "/PocketId/start\" method=\"get\"><button type=\"submit\" "
        + "class=\"raised button-submit block emby-button\"><span>Sign in with Pocket ID</span></button></form>";

    private readonly Lock _lock = new();

    /// <summary>Makes the line for a public URL, for an administrator who wants to add it by hand.</summary>
    /// <param name="publicUrl">The public URL.</param>
    /// <returns>The HTML.</returns>
    public static string Create(string publicUrl) => Before + HtmlEncoder.Default.Encode(publicUrl) + After;

    /// <summary>Finds out about the button.</summary>
    /// <param name="publicUrl">The public URL.</param>
    /// <returns>Its state, and whether what is there leads to the public URL.</returns>
    public (LoginButtonState State, bool PointsHere) Find(string publicUrl)
    {
        var text = server.GetLoginBranding().Text ?? string.Empty;
        return (Describe(text, publicUrl), text.Contains($"\"{HtmlEncoder.Default.Encode(publicUrl)}/PocketId/start\"", StringComparison.Ordinal));
    }

    /// <summary>Adds the button, or corrects its address.</summary>
    /// <param name="publicUrl">The public URL.</param>
    /// <exception cref="LoginButtonEditedException">Somebody changed it by hand.</exception>
    public void Add(string publicUrl) => Change(text => Add(text, publicUrl));

    /// <summary>Removes the button and nothing else.</summary>
    /// <exception cref="LoginButtonEditedException">Somebody changed it by hand.</exception>
    public void Remove() => Change(Remove);

    /// <summary>Finds out about the button in a text.</summary>
    /// <param name="text">The login text.</param>
    /// <param name="publicUrl">The public URL.</param>
    /// <returns>The state.</returns>
    internal static LoginButtonState Describe(string text, string publicUrl)
    {
        var ours = Pattern().Match(text);
        var rest = ours.Success ? text.Remove(ours.Index, ours.Length) : text;
        return rest.Contains("pocketid-button", StringComparison.OrdinalIgnoreCase) || rest.Contains("/PocketId/start", StringComparison.OrdinalIgnoreCase)
            ? LoginButtonState.Edited
            : !ours.Success ? LoginButtonState.None
            : ours.Value.TrimEnd('\r', '\n') == Create(publicUrl) ? LoginButtonState.Current
            : LoginButtonState.OldAddress;
    }

    /// <summary>Adds the button to a text, or corrects its address.</summary>
    /// <param name="text">The login text.</param>
    /// <param name="publicUrl">The public URL.</param>
    /// <returns>The new text.</returns>
    /// <exception cref="LoginButtonEditedException">Somebody changed it by hand.</exception>
    internal static string Add(string text, string publicUrl) => Describe(text, publicUrl) switch
    {
        LoginButtonState.Edited => throw new LoginButtonEditedException(),
        // An empty line ends the HTML, so that what follows is read as it was before.
        LoginButtonState.None => text.Length == 0 ? Create(publicUrl) : Create(publicUrl) + "\n\n" + text,
        _ => Pattern().Replace(text, m => Create(publicUrl) + m.Groups["end"].Value),
    };

    /// <summary>Removes the button from a text, with the empty line that came with it.</summary>
    /// <param name="text">The login text.</param>
    /// <returns>The text as it was without the button.</returns>
    /// <exception cref="LoginButtonEditedException">Somebody changed it by hand.</exception>
    internal static string Remove(string text) => Describe(text, string.Empty) == LoginButtonState.Edited
        ? throw new LoginButtonEditedException()
        : Pattern().Replace(text, string.Empty);

    [GeneratedRegex("<form class=\"pocketid-button\" action=\"[^\"<>]*/PocketId/start\" method=\"get\"><button type=\"submit\" class=\"raised button-submit block emby-button\"><span>Sign in with Pocket ID</span></button></form>(?<end>(?:\\r?\\n){0,2})")]
    private static partial Regex Pattern();

    private void Change(Func<string, string> change)
    {
        lock (_lock)
        {
            var (oldText, css) = server.GetLoginBranding();
            var old = oldText ?? string.Empty;
            var text = change(old);
            if (text != old)
            {
                server.SetLoginBranding(text.Length == 0 ? null : text, css);
            }
        }
    }
}
