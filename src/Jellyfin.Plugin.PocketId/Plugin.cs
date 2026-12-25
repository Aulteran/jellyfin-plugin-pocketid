using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.PocketId;

/// <summary>Entry point that Jellyfin creates at start-up.</summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The permanent plugin ID. Changing it would make Jellyfin see a different plugin.</summary>
    public static readonly Guid PluginId = new("e871e985-0403-4c04-95bf-aeb8f911d5ff");

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Jellyfin's data folders.</param>
    /// <param name="xmlSerializer">Jellyfin's settings serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
    }

    /// <inheritdoc />
    public override string Name => "Pocket ID for Jellyfin (unofficial)";

    /// <inheritdoc />
    public override string Description => "Unofficial plugin that manages Jellyfin users from Pocket ID.";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    /// <remarks>
    /// Jellyfin gives these two files to anybody, without a login. They hold nothing but the empty page: everything on it
    /// comes from the administrator's addresses. The page is first because Jellyfin opens the first one from the plugin list.
    /// </remarks>
    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new()
        {
            Name = "PocketId",
            DisplayName = "Pocket ID",
            EmbeddedResourcePath = "Jellyfin.Plugin.PocketId.Admin.Page.admin.html",
            EnableInMainMenu = true,
            MenuIcon = "badge",
        },
        new() { Name = "PocketId.js", EmbeddedResourcePath = "Jellyfin.Plugin.PocketId.Admin.Page.admin.js" },
    ];
}
