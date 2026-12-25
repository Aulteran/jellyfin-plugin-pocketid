using System.Reflection;
using System.Text.Json;
using MediaBrowser.Common.Plugins;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>meta.json is what Jellyfin reads, so it must agree with the compiled plugin.</summary>
public class MetadataTests
{
    private static readonly PluginManifest Meta =
        JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "meta.json")))!;

    [Fact]
    public void Id_and_version_match_the_assembly()
    {
        Assert.Equal(Plugin.PluginId, Meta.Id);
        Assert.Equal(typeof(Plugin).Assembly.GetName().Version!.ToString(), Meta.Version);
    }

    [Fact]
    public void Target_ABI_is_the_Jellyfin_version_the_plugin_was_compiled_against()
    {
        var controller = Assert.Single(
            typeof(Plugin).Assembly.GetReferencedAssemblies(), a => a.Name == "MediaBrowser.Common");
        Assert.Equal("12.0.0.0", Meta.TargetAbi);
        Assert.Equal(Version.Parse(Meta.TargetAbi), controller.Version);
    }

    [Fact]
    public void The_name_says_that_the_plugin_is_unofficial() =>
        Assert.Contains("unofficial", Meta.Name, StringComparison.OrdinalIgnoreCase);
}
