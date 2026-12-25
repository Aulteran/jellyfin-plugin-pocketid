using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.PocketId.Probe;

/// <summary>A lab-only plugin. It has unprotected endpoints and must never run on a real server.</summary>
public sealed class ProbePlugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
    : BasePlugin<BasePluginConfiguration>(applicationPaths, xmlSerializer)
{
    /// <inheritdoc />
    public override string Name => "Pocket ID lab probe";

    /// <inheritdoc />
    public override Guid Id => new("57ef9b76-80a5-486b-85da-e410c4c489c7");
}
