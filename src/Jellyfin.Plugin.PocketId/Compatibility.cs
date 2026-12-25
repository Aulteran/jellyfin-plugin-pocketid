namespace Jellyfin.Plugin.PocketId;

/// <summary>Which Jellyfin versions the plugin was tested with. Jellyfin loads it on any later one too.</summary>
public static class Compatibility
{
    /// <summary>The newest Jellyfin version that all lab tests passed on. Raise it only together with them.</summary>
    public static readonly Version LastTested = new(12, 4);

    /// <summary>Checks whether a Jellyfin version is newer than the last one tested. Only the first two numbers count.</summary>
    /// <param name="version">The version.</param>
    /// <returns>Whether it is newer.</returns>
    public static bool IsNewerThanTested(Version version) => new Version(version.Major, version.Minor) > LastTested;
}
