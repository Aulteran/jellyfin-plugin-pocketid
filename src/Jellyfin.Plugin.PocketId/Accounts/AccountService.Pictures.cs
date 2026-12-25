using Jellyfin.Plugin.PocketId.Pictures;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <content>The picture of an account.</content>
public sealed partial class AccountService
{
    /// <summary>
    /// Gives an account the person's picture from Pocket ID. A picture that somebody set in Jellyfin stays, and one that
    /// somebody deleted stays away until Pocket ID has another one.
    /// </summary>
    /// <param name="person">The person.</param>
    /// <param name="userId">The Jellyfin user ID.</param>
    /// <param name="picture">The picture.</param>
    /// <returns>Whether that is done. If not, the picture was just written, and somebody has to look again in a moment.</returns>
    public Task<bool> ApplyPictureAsync(PersonKey person, Guid userId, Picture picture) => LockedAsync(async () =>
    {
        // The download took time. The link, the settings and the user may be others by now.
        var state = store.Current;
        if (state.Settings?.IssuerUrl != person.Issuer || state.LinkOf(person) is not { Access: AccessState.Granted } link
            || link.UserId != userId || server.Find(userId) is null)
        {
            return true;
        }

        var files = new PictureFiles(server);
        var path = files.PathOf(userId, picture);
        var current = server.GetPicture(userId);
        if (current is not null && !PictureFiles.IsOurs(userId, current))
        {
            files.DeleteOthers(userId, null);
            return true;
        }

        var last = state.Pictures.FirstOrDefault(p => p.UserId == userId)?.Hash;
        if (current is null && last == picture.Hash)
        {
            files.DeleteOthers(userId, null);
            return true;
        }

        if (current == path && File.Exists(path))
        {
            files.DeleteOthers(userId, path);
            if (last != picture.Hash)
            {
                store.Update(s => s.WithPicture(new PluginPicture(userId, picture.Hash)));
                Log.PictureSet(logger, userId);
            }

            return true;
        }

        await files.WriteAsync(path, picture.Content).ConfigureAwait(false);
        await server.SetPictureAsync(userId, current, path).ConfigureAwait(false);
        return false;
    });
}
