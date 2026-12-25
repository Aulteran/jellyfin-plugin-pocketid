using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.PocketId;

/// <summary>
/// Empty on purpose. Jellyfin returns this object, whole, from its own plugin configuration endpoint
/// and accepts changes to it there without our checks. The plugin's settings are in
/// <see cref="State.StateStore"/> instead.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration;
