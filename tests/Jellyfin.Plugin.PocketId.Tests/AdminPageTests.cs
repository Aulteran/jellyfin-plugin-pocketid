using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.PocketId.Admin;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>What can be said about the page without a browser. docs/TESTING.md has the list to look at in one.</summary>
public sealed partial class AdminPageTests
{
    public static readonly string Script = Read("PocketId.js");
    private static readonly string Html = Read("PocketId");

    [Fact]
    public void The_page_loads_nothing_from_outside_and_no_script_of_its_own()
    {
        foreach (var file in new[] { Html, Script })
        {
            Assert.All(AddressPattern().Matches(file), m => Assert.EndsWith("example.com", m.Value, StringComparison.Ordinal));
            Assert.DoesNotContain("import", file.Replace("important", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        }

        foreach (var part in new[] { "<script", "<link", "<img", "<iframe", " src=", " href=", "url(", " onclick", "${" })
        {
            Assert.DoesNotContain(part, Html, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("data-controller=\"__plugin/PocketId.js\"", Html, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_is_inserted_as_HTML()
    {
        // Jellyfin's own message boxes are left out too: some of them take HTML.
        foreach (var part in new[]
        {
            "innerHTML", "outerHTML", "insertAdjacentHTML", "createContextualFragment", "DOMParser", "document.write", "srcdoc",
            "setHTML", "eval(", "Function(", "Dashboard.",
        })
        {
            Assert.DoesNotContain(part, Script, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_script_finds_everything_it_asks_for()
    {
        var ids = IdPattern().Matches(Html).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        var asked = FindPattern().Matches(Script).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(asked.Count > 30);
        Assert.Empty(asked.Except(ids));
        Assert.Empty(ReferencePattern().Matches(Html).SelectMany(m => m.Groups[1].Value.Split(' ')).Except(ids));

        // Problems with a setting are shown below its field.
        foreach (var name in new[] { "publicUrl", "issuerUrl", "clientId", "clientSecret", "groupName", "recoveryAdminId", "scimGroupId" })
        {
            Assert.Contains($"name=\"{name}\"", Html, StringComparison.Ordinal);
            Assert.Contains($"pid{char.ToUpperInvariant(name[0])}{name[1..]}Error", ids);
        }
    }

    [Fact]
    public void Every_tab_has_its_panel_and_every_warning_leads_to_a_place_on_its_tab()
    {
        var tabs = TabPattern().Matches(Html).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(TabNamesPattern().Match(Script).Groups[1].Value, string.Join(", ", tabs.Select(t => $"'{t}'")));
        Assert.All(tabs, t => Assert.Contains($"<div id=\"pidPanel{t}\" role=\"tabpanel\" aria-labelledby=\"pidTab{t}\"", Html, StringComparison.Ordinal));
        Assert.Equal(tabs.Count, PanelPattern().Count(Html));

        var places = PlacePattern().Matches(Script);
        Assert.True(places.Count > 15);
        Assert.All(places, p =>
        {
            var panel = Html.IndexOf($"id=\"pidPanel{p.Groups[1].Value}\"", StringComparison.Ordinal);
            var target = Html.IndexOf($" id=\"{p.Groups[2].Value}\"", StringComparison.Ordinal);
            var next = Html.IndexOf("role=\"tabpanel\"", panel + 60, StringComparison.Ordinal);
            Assert.True(panel > 0 && target > panel && (next < 0 || target < next), p.Value);
        });
    }

    [Fact]
    public void Every_field_has_a_label()
    {
        var fields = FieldPattern().Matches(Html).Select(m => m.Value).ToList();
        Assert.True(fields.Count > 10);
        Assert.All(fields, f => Assert.True(
            f.Contains("type=\"radio\"", StringComparison.Ordinal) // Inside its label.
            || Html.Contains($"<label for=\"{IdPattern().Match(f).Groups[1].Value}\">", StringComparison.Ordinal), f));
    }

    [Fact]
    public void Every_fixed_word_has_a_text()
    {
        string[] warnings =
        [
            "signOutPending", "administratorWithoutAccess", "recoveryAdministratorUnusable", "passwordSettingPending", "passwordRefusedOutsideSetting",
            "setupAccountLeftOver", "jellyfinNotTested", "linkedToOtherIssuer", "scimGroupNotChosen", "scimGroupNotSent",
            "scimGroupLooksDifferent", "loginButtonOldAddress", "recoveryAdministratorLockout", "recoveryAdministratorNoRemoteAccess",
            "recoveryAdministratorSchedule", "recoveryAdministratorClosedNow",
        ];
        string[] words =
        [
            .. Enum.GetNames<ScimProblem>(), .. Enum.GetNames<ConnectionResult>(), .. Enum.GetNames<AccessState>(),
            .. Enum.GetNames<LoginButtonState>(), .. Enum.GetNames<StoreCondition>().Where(n => n != nameof(StoreCondition.Ready)),
        ];
        Assert.All(words, w => Assert.Matches($"(?m)^ +{w}: ", Script));

        // A warning has its text, and a title with its place.
        Assert.All(warnings, w => Assert.Matches($"(?m)^ +{w}: (w|\\(w, name\\)|\\(\\)) => ", Script));
        Assert.All(warnings, w => Assert.Matches($"(?m)^ +{w}: \\['", Script));
        Assert.All(Enum.GetNames<PasswordMode>(), m => Assert.Contains($"value=\"{m}\"", Html, StringComparison.Ordinal));
    }

    private static string Read(string name)
    {
        // The pages do not depend on the paths that the constructor needs.
        var plugin = (Plugin)RuntimeHelpers.GetUninitializedObject(typeof(Plugin));
        var page = plugin.GetPages().Single(p => p.Name == name);
        using var stream = typeof(Plugin).Assembly.GetManifestResourceStream(page.EmbeddedResourcePath)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex("(?:https?:)?//(?!(?: |$))[a-zA-Z0-9.-]*[a-zA-Z0-9]")]
    private static partial Regex AddressPattern();

    [GeneratedRegex(" id=\"([^\"]+)\"")]
    private static partial Regex IdPattern();

    [GeneratedRegex("(?:find\\(|\\[)'(pid\\w+)'")]
    private static partial Regex FindPattern();

    [GeneratedRegex(" (?:for|form|aria-labelledby|aria-describedby|aria-controls|data-copy)=\"([^\"]+)\"")]
    private static partial Regex ReferencePattern();

    [GeneratedRegex("<button id=\"pidTab([A-Z][a-z]+)\" type=\"button\" role=\"tab\" aria-controls=\"pidPanel\\1\"")]
    private static partial Regex TabPattern();

    [GeneratedRegex("role=\"tabpanel\"")]
    private static partial Regex PanelPattern();

    [GeneratedRegex("const tabNames = \\[([^\\]]+)\\]")]
    private static partial Regex TabNamesPattern();

    /// <summary>A tab and what is on it, one after the other, as warnings and the lines of the overview have them.</summary>
    [GeneratedRegex("'(Connection|People|Sync|Passwords)',(?: target:)? *'(pid\\w+)'")]
    private static partial Regex PlacePattern();

    [GeneratedRegex("<(?:input|select)[^>]*>")]
    private static partial Regex FieldPattern();
}
