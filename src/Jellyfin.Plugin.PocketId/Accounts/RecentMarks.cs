namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>Remembers for a while that something happened. In memory, and only <see cref="AccountService"/>'s gate protects it.</summary>
/// <typeparam name="T">What it happened to.</typeparam>
/// <param name="time">The clock.</param>
/// <param name="capacity">The most marks to keep. When it is full there is no new one; an old one never goes early.</param>
internal sealed class RecentMarks<T>(TimeProvider time, int capacity)
    where T : notnull
{
    private readonly Dictionary<T, (DateTimeOffset At, DateTimeOffset Until)> _marks = [];

    /// <summary>Makes or renews a mark.</summary>
    /// <param name="key">What it is about.</param>
    /// <param name="until">When it can be forgotten.</param>
    /// <returns>Whether there was room.</returns>
    public bool TryAdd(T key, DateTimeOffset until)
    {
        var now = time.GetUtcNow();
        if (_marks.Count >= capacity && !_marks.ContainsKey(key))
        {
            foreach (var old in _marks.Where(m => m.Value.Until <= now).Select(m => m.Key).ToList())
            {
                _marks.Remove(old);
            }

            if (_marks.Count >= capacity)
            {
                return false;
            }
        }

        _marks[key] = (now, until);
        return true;
    }

    /// <summary>Finds out when something last happened.</summary>
    /// <param name="key">What it is about.</param>
    /// <returns>The time, or null.</returns>
    public DateTimeOffset? Find(T key) =>
        _marks.TryGetValue(key, out var mark) && mark.Until > time.GetUtcNow() ? mark.At : null;
}
