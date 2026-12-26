using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PocketId.Admin;
using Jellyfin.Plugin.PocketId.Tests.Support;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>The login text belongs to the administrator. Only the plugin's own line in it is the plugin's.</summary>
public sealed class LoginButtonTests
{
    private const string Url = "https://example.com";
    private static readonly string Button = LoginButton.Create(Url);

    [Theory]
    [InlineData("")]
    [InlineData("# Welcome\r\n\r\nKeep this text.")]
    public void Password_presentation_preserves_branding_and_can_be_updated_and_removed(string text)
    {
        const string customCss = "@import url(\"theme.css\");\r\nbody { color: red; }\r\n";
        var server = new FakeJellyfin { LoginText = LoginButton.Add(text, Url), CustomCss = customCss };
        var button = new LoginButton(server);
        var original = server.LoginText;
        Assert.True(button.SetPasswordPresentation(Url));
        var installed = server.LoginText;
        Assert.Contains("Admin Login", installed, StringComparison.Ordinal);
        Assert.DoesNotContain("<style", installed, StringComparison.Ordinal);
        Assert.Contains($"{Url}/PocketId/login.css", server.CustomCss, StringComparison.Ordinal);
        Assert.EndsWith(customCss, server.CustomCss, StringComparison.Ordinal);
        var installedCss = server.CustomCss;
        Assert.True(button.SetPasswordPresentation(Url));
        Assert.Equal(installed, server.LoginText);
        Assert.Equal(installedCss, server.CustomCss);
        Assert.True(button.SetPasswordPresentation("https://other.example"));
        Assert.Equal(installed, server.LoginText);
        Assert.Contains("https://other.example/PocketId/login.css", server.CustomCss, StringComparison.Ordinal);
        Assert.True(button.SetPasswordPresentation(null));
        Assert.Equal(original, server.LoginText);
        Assert.Equal(customCss, server.CustomCss);
    }

    [Fact]
    public void Existing_presentation_moves_its_import_into_custom_css()
    {
        const string text = "Existing branding";
        const string oldStyle = """<style>@import url("https://example.com/PocketId/login.css");</style>""";
        var server = new FakeJellyfin { LoginText = text };
        var button = new LoginButton(server);
        Assert.True(button.SetPasswordPresentation(Url));
        var migratedText = server.LoginText;
        var migratedCss = server.CustomCss;
        server.LoginText = migratedText!.Replace("<label", oldStyle + "<label", StringComparison.Ordinal);
        server.CustomCss = null;
        Assert.True(button.SetPasswordPresentation(Url));
        Assert.Equal(migratedText, server.LoginText);
        Assert.Equal(migratedCss, server.CustomCss);
        Assert.True(button.SetPasswordPresentation(null));
        Assert.Equal(text, server.LoginText);
        Assert.Null(server.CustomCss);
    }

    [Fact]
    public void Edited_password_presentation_is_left_alone()
    {
        var server = new FakeJellyfin();
        var button = new LoginButton(server);
        Assert.True(button.SetPasswordPresentation(Url));
        server.LoginText = server.LoginText!.Replace("Admin Login", "Edited", StringComparison.Ordinal);
        var edited = server.LoginText;
        Assert.False(button.SetPasswordPresentation(null));
        Assert.False(button.SetPasswordPresentation(Url));
        Assert.Equal(edited, server.LoginText);
    }

    [Fact]
    public void Edited_css_import_is_left_alone()
    {
        var server = new FakeJellyfin { LoginText = LoginButton.Add("Welcome", Url) };
        var button = new LoginButton(server);
        Assert.True(button.SetPasswordPresentation(Url));
        var text = server.LoginText;
        var css = server.CustomCss = server.CustomCss!.Replace("login.css", "custom.css", StringComparison.Ordinal);
        Assert.False(button.SetPasswordPresentation(null));
        Assert.False(button.SetPasswordPresentation(Url));
        Assert.Equal(text, server.LoginText);
        Assert.Equal(css, server.CustomCss);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Welcome")]
    [InlineData("\n\nWelcome\n")]
    [InlineData("# Welcome\r\n\r\n- one\r\n- two\r\n")]
    [InlineData("<form action=\"https://example.com/search\"><button type=\"submit\">Search</button></form>")]
    [InlineData("    code <!-- comment -->")]
    public void Adding_and_removing_leaves_the_text_as_it_was(string text)
    {
        var added = LoginButton.Add(text, Url);
        Assert.StartsWith(Button, added, StringComparison.Ordinal);
        Assert.EndsWith(text, added, StringComparison.Ordinal);
        Assert.Equal(LoginButtonState.Current, LoginButton.Describe(added, Url));
        Assert.Equal(added, LoginButton.Add(added, Url));
        Assert.Equal(text, LoginButton.Remove(added));
        Assert.Equal(text, LoginButton.Remove(text));
    }

    [Fact]
    public void Text_that_was_changed_around_the_button_stays()
    {
        // Moved to the middle, with a browser's line endings, and with another address.
        var old = LoginButton.Create("https://old.example.com");
        var text = $"Before\r\n\r\n{old}\r\n\r\nAfter";
        Assert.Equal(LoginButtonState.OldAddress, LoginButton.Describe(text, Url));
        Assert.Equal($"Before\r\n\r\n{Button}\r\n\r\nAfter", LoginButton.Add(text, Url));
        Assert.Equal("Before\r\n\r\nAfter", LoginButton.Remove(text));
        Assert.Equal("Before ", LoginButton.Remove("Before " + Button));
    }

    [Fact]
    public void A_button_that_somebody_edited_is_left_alone()
    {
        foreach (var text in new[]
        {
            Button.Replace("Sign in with Pocket ID", "Family login", StringComparison.Ordinal),
            Button.Replace("method=\"get\"", "method=\"get\" target=\"_blank\"", StringComparison.Ordinal),
            Button.Replace("</form>", string.Empty, StringComparison.Ordinal),
            Button.Replace("raised", "raised big", StringComparison.Ordinal),
            Button + "\n\n" + Button,
            Button + "\n\n[Sign in](https://example.com/PocketId/start)",
            "<a href=\"/pocketid/start\">Sign in</a>",
        })
        {
            Assert.Equal(LoginButtonState.Edited, LoginButton.Describe(text, Url));
            Assert.Throws<LoginButtonEditedException>(() => LoginButton.Add(text, Url));
            Assert.Throws<LoginButtonEditedException>(() => LoginButton.Remove(text));
        }
    }

    [Fact]
    public void The_address_cannot_leave_its_attribute()
    {
        var button = LoginButton.Create("https://example.com/a\"><script>'&");
        Assert.DoesNotContain("<script", button, StringComparison.Ordinal);
        Assert.Equal(2, button.Split("<form").Length);
        Assert.DoesNotContain('\n', button);
    }

    [Fact]
    public void Login_styles_apply_only_to_a_capable_browser_on_a_page_with_the_button_and_the_marker()
    {
        const string guard = "@supports selector(:has(*)) and selector(&)";
        const string scope = """#loginPage:has(.pocketid-button button[type="submit"]):has(.pocketid-admin-login-label[hidden] #pocketid-admin-login)""";
        Assert.StartsWith(guard + " {", LoginButton.PresentationStyles, StringComparison.Ordinal);

        // Reading the declarations also proves that the braces are balanced.
        var declarations = Declarations(LoginButton.PresentationStyles);
        Assert.NotEmpty(declarations);
        Assert.All(declarations, d => Assert.Equal([guard, scope], d.Blocks.Take(2)));
    }

    [Theory]
    [InlineData("script")]
    [InlineData("url(")]
    [InlineData("@import")]
    [InlineData("expression(")]
    [InlineData("<")]
    public void Login_styles_load_and_run_nothing(string text) =>
        Assert.DoesNotContain(text, LoginButton.PresentationStyles, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Forgot_password_can_be_used_while_the_admin_window_is_open()
    {
        const string closed = "&:not(:has(#pocketid-admin-login:checked))";
        const string open = "&:has(#pocketid-admin-login:checked)";
        var declarations = Declarations(LoginButton.PresentationStyles);

        // Whatever hides it, by its name or with the other buttons, is for the closed window or leaves it out.
        var hiding = declarations
            .Where(d => d.Text.StartsWith("display: none", StringComparison.Ordinal) || d.Text.StartsWith("visibility: hidden", StringComparison.Ordinal))
            .Select(d => string.Join(' ', d.Blocks.Skip(2)))
            .Where(s => s.Contains("btnForgotPassword", StringComparison.Ordinal) || s.Contains("emby-button", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(hiding);
        Assert.All(hiding, s => Assert.True(
            s.StartsWith(closed, StringComparison.Ordinal) || s.Contains(":not(.btnForgotPassword)", StringComparison.Ordinal), s));

        // With the window open it is put in front of the backdrop.
        Assert.Contains(declarations, d => d.Text == "z-index: 1201"
            && d.Blocks.Skip(2).SequenceEqual([open, "& .readOnlyContent > .btnForgotPassword"]));
    }

    // Each declaration, with the blocks around it from the outermost one. Enough for the plugin's own styles.
    private static List<(string[] Blocks, string Text)> Declarations(string styles)
    {
        var declarations = new List<(string[] Blocks, string Text)>();
        var blocks = new List<string>();
        var buffer = new StringBuilder();
        foreach (var c in Regex.Replace(styles, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline))
        {
            if (c is not ('{' or '}' or ';'))
            {
                buffer.Append(c);
                continue;
            }

            var text = buffer.ToString().Trim();
            buffer.Clear();
            if (c == '{')
            {
                blocks.Add(text);
                continue;
            }

            if (text.Length > 0)
            {
                declarations.Add(([.. blocks], text));
            }

            if (c == '}')
            {
                Assert.NotEmpty(blocks);
                blocks.RemoveAt(blocks.Count - 1);
            }
        }

        Assert.Empty(blocks);
        Assert.Empty(buffer.ToString().Trim());
        return declarations;
    }
}
