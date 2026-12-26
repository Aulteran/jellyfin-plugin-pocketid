using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>
/// Looks again at sessions that the plugin has ended, and ends those that are back. Jellyfin writes a session's last activity
/// during a request and then puts the session back in its memory, also if it was ended in between. Nothing is stored:
/// what comes back is only in memory, so a restart ends it too.
/// </summary>
/// <param name="server">Jellyfin.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
internal sealed class EndedSessions(IJellyfinServer server, TimeProvider time, ILogger logger) : IDisposable
{
    private const int Capacity = 10_000;

    /// <summary>One after the other: 1 and 5 seconds after the end.</summary>
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4)];

    private readonly CancellationTokenSource _stop = new();
    private int _count;

    /// <summary>Has sessions looked at again later, and returns at once.</summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="tokenHashes">The token hashes of exactly the sessions that were ended. No later one is touched.</param>
    public void CheckLater(Guid userId, IReadOnlyList<string> tokenHashes)
    {
        if (tokenHashes.Count == 0 || _stop.IsCancellationRequested)
        {
            return;
        }

        if (Interlocked.Add(ref _count, tokenHashes.Count) > Capacity)
        {
            Interlocked.Add(ref _count, -tokenHashes.Count);
            Log.TooManyToCheck(logger, userId);
            return;
        }

        _ = CheckAsync(userId, tokenHashes, _stop.Token);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _stop.Cancel();
        _stop.Dispose();
    }

    private async Task CheckAsync(Guid userId, IReadOnlyList<string> tokenHashes, CancellationToken stop)
    {
        try
        {
            foreach (var wait in Waits)
            {
                await Task.Delay(wait, time, stop).ConfigureAwait(false);
                try
                {
                    foreach (var hash in server.GetSessions(userId).Intersect(tokenHashes).ToList())
                    {
                        await server.EndSessionAsync(userId, hash).ConfigureAwait(false);
                        Log.EndedAgain(logger, userId);
                    }
                }
                catch (Exception exception)
                {
                    // Nobody waits for this. The next round tries again.
                    Log.EndingAgainFailed(logger, userId, exception);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Jellyfin is stopping.
        }
        finally
        {
            Interlocked.Add(ref _count, -tokenHashes.Count);
        }
    }
}
