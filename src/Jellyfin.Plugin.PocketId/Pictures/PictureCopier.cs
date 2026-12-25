using System.Threading.Channels;
using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Pictures;

/// <summary>
/// Copies pictures after sign-ins, one at a time and in the background, so that a sign-in never waits for one or fails because
/// of one. Whatever goes wrong is logged and tried again at the person's next sign-in.
/// </summary>
/// <param name="download">Reads pictures.</param>
/// <param name="accounts">The accounts.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
public sealed class PictureCopier(
    PictureDownload download, AccountService accounts, TimeProvider time, ILogger<PictureCopier> logger) : BackgroundService
{
    /// <summary>How many people can wait. More than that are left out until their next sign-in.</summary>
    internal const int Capacity = 50;

    private const int Attempts = 4;

    /// <summary>
    /// Jellyfin notes the time of a person's first request by saving the whole user as it was when the request began. That can
    /// undo the change, so look again after this time.
    /// </summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private readonly Channel<(PersonKey Person, Guid UserId)> _waiting =
        Channel.CreateBounded<(PersonKey, Guid)>(new BoundedChannelOptions(Capacity) { SingleReader = true });

    /// <summary>Asks for the picture of someone who has just signed in. Returns at once.</summary>
    /// <param name="identity">The person.</param>
    /// <param name="userId">The Jellyfin user ID.</param>
    public void Add(PocketIdIdentity identity, Guid userId)
    {
        if (identity.Picture is null)
        {
            return;
        }

        if (!PictureDownload.IsPictureOf(identity.Person, identity.Picture))
        {
            Log.PictureSkipped(logger, userId, "other_address");
        }
        else if (!_waiting.Writer.TryWrite((identity.Person, userId)))
        {
            Log.PictureSkipped(logger, userId, "too_many_waiting");
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (person, userId) in _waiting.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await CopyAsync(person, userId, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Jellyfin is stopping.
        }
    }

    // An exception that left ExecuteAsync would stop Jellyfin.
    private async Task CopyAsync(PersonKey person, Guid userId, CancellationToken stoppingToken)
    {
        try
        {
            var picture = await download.GetAsync(person, stoppingToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                if (await accounts.ApplyPictureAsync(person, userId, picture).ConfigureAwait(false))
                {
                    return;
                }

                await Task.Delay(Settle, time, stoppingToken).ConfigureAwait(false);
            }

            Log.PictureSkipped(logger, userId, "not_kept");
        }
        catch (PictureRefusedException exception)
        {
            Log.PictureSkipped(logger, userId, exception.Message);
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Jellyfin is stopping. The next sign-in tries again.
        }
        catch (Exception exception)
        {
            // Only the type: a message could hold an address or a path.
            Log.PictureSkipped(logger, userId, exception.GetType().Name);
        }
    }
}
