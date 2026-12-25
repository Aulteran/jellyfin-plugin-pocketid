using Jellyfin.Plugin.PocketId.Accounts;

namespace Jellyfin.Plugin.PocketId.Pictures;

/// <summary>
/// The plugin's picture files, next to Jellyfin's own. Their names say whose they are and what is in them. Jellyfin calls a
/// picture that somebody uploads "profile", so the name alone shows who set it, also after a crash.
/// </summary>
/// <param name="server">Jellyfin.</param>
public sealed class PictureFiles(IJellyfinServer server)
{
    /// <summary>Gets the path of a picture.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <param name="picture">The picture.</param>
    /// <returns>The path.</returns>
    public string PathOf(Guid userId, Picture picture) =>
        Path.Combine(server.PictureFolder, Prefix(userId) + picture.Hash + picture.Extension);

    /// <summary>Checks whether the plugin made a file for this user.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <param name="path">The path.</param>
    /// <returns>Whether it did.</returns>
    public static bool IsOurs(Guid userId, string path) =>
        Path.GetFileName(path).StartsWith(Prefix(userId), StringComparison.Ordinal);

    /// <summary>Writes a file. It has its name only once it is complete.</summary>
    /// <param name="path">The path.</param>
    /// <param name="content">The content.</param>
    /// <returns>A task.</returns>
    public async Task WriteAsync(string path, byte[] content)
    {
        Directory.CreateDirectory(server.PictureFolder);
        await File.WriteAllBytesAsync(path + ".tmp", content).ConfigureAwait(false);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Deletes the plugin's files for a user, except one.</summary>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <param name="keep">The path to keep, or null.</param>
    public void DeleteOthers(Guid userId, string? keep)
    {
        if (!Directory.Exists(server.PictureFolder))
        {
            return;
        }

        foreach (var file in Directory.GetFiles(server.PictureFolder, Prefix(userId) + "*"))
        {
            if (Path.GetFileName(file) != Path.GetFileName(keep))
            {
                File.Delete(file);
            }
        }
    }

    private static string Prefix(Guid userId) => $"pocketid-{userId:N}-";
}
