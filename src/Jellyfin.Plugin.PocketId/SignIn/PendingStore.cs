namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>
/// Short-lived, single-use values in memory. When it is full the oldest entry goes, so someone who
/// starts thousands of sign-ins cannot stop others from starting one.
/// </summary>
/// <typeparam name="T">What is kept.</typeparam>
/// <param name="time">The clock.</param>
/// <param name="lifetime">How long an entry can be used.</param>
/// <param name="capacity">The most entries to keep.</param>
public sealed class PendingStore<T>(TimeProvider time, TimeSpan lifetime, int capacity)
    where T : class
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _oldestFirst = new();

    /// <summary>Gets the number of entries.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Keeps a value.</summary>
    /// <param name="key">The secret that will be used to ask for it. Only its hash is kept.</param>
    /// <param name="value">The value.</param>
    public void Add(string key, T value)
    {
        lock (_lock)
        {
            RemoveExpired();
            if (_entries.Count >= capacity)
            {
                RemoveOldest();
            }

            var entry = new Entry(Secrets.Hash(key), value, time.GetUtcNow() + lifetime);
            _entries.Add(entry.Key, _oldestFirst.AddLast(entry));
        }
    }

    /// <summary>Takes a value out. It can never be taken again.</summary>
    /// <param name="key">The secret.</param>
    /// <returns>The value, or null if there is none or it is too old.</returns>
    public T? Take(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 256)
        {
            return null;
        }

        lock (_lock)
        {
            RemoveExpired();
            if (!_entries.Remove(Secrets.Hash(key), out var node))
            {
                return null;
            }

            _oldestFirst.Remove(node);
            return node.Value.Value;
        }
    }

    private void RemoveExpired()
    {
        while (_oldestFirst.First is { } oldest && oldest.Value.Expires <= time.GetUtcNow())
        {
            RemoveOldest();
        }
    }

    private void RemoveOldest()
    {
        _entries.Remove(_oldestFirst.First!.Value.Key);
        _oldestFirst.RemoveFirst();
    }

    private sealed record Entry(string Key, T Value, DateTimeOffset Expires);
}
