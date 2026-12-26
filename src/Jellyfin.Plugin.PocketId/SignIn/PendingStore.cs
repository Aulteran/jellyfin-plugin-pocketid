namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>
/// Short-lived, single-use values in memory, each with an owner: somebody who has proved who they are, or for an app that
/// waits, its network. When an owner has too many, their own oldest one goes, so one owner cannot push out those of others.
/// </summary>
/// <typeparam name="T">What is kept.</typeparam>
/// <param name="time">The clock.</param>
/// <param name="lifetime">How long an entry can be used.</param>
/// <param name="capacity">The most entries to keep. The oldest goes when it is full.</param>
/// <param name="perOwner">The most entries to keep for one owner.</param>
public sealed class PendingStore<T>(TimeProvider time, TimeSpan lifetime, int capacity, int perOwner)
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
    /// <param name="owner">Who it is for.</param>
    /// <param name="value">The value.</param>
    public void Add(string key, object owner, T value)
    {
        lock (_lock)
        {
            RemoveExpired();
            var own = _oldestFirst.Where(e => e.Owner.Equals(owner)).ToList();
            if (own.Count >= perOwner)
            {
                Remove(_entries[own[0].Key]);
            }
            else if (_entries.Count >= capacity)
            {
                Remove(_oldestFirst.First!);
            }

            var entry = new Entry(Secrets.Hash(key), owner, value, time.GetUtcNow() + lifetime);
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
            if (!_entries.TryGetValue(Secrets.Hash(key), out var node))
            {
                return null;
            }

            Remove(node);
            return node.Value.Value;
        }
    }

    /// <summary>Looks at a value and leaves it in.</summary>
    /// <param name="key">The secret.</param>
    /// <returns>The value, or null if there is none or it is too old.</returns>
    public T? Find(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 256)
        {
            return null;
        }

        lock (_lock)
        {
            RemoveExpired();
            return _entries.TryGetValue(Secrets.Hash(key), out var node) ? node.Value.Value : null;
        }
    }

    /// <summary>Puts a value back that was taken out and not used up. It gets no more time than it had.</summary>
    /// <param name="key">The secret.</param>
    /// <param name="owner">Who it is for.</param>
    /// <param name="value">The value.</param>
    /// <param name="expires">When it was going to expire.</param>
    public void PutBack(string key, object owner, T value, DateTimeOffset expires)
    {
        lock (_lock)
        {
            // The list stays in the order in which its entries expire.
            var before = _oldestFirst.Last;
            while (before is not null && before.Value.Expires > expires)
            {
                before = before.Previous;
            }

            var entry = new Entry(Secrets.Hash(key), owner, value, expires);
            _entries.Add(entry.Key, before is null ? _oldestFirst.AddFirst(entry) : _oldestFirst.AddAfter(before, entry));
        }
    }

    private void RemoveExpired()
    {
        while (_oldestFirst.First is { } oldest && oldest.Value.Expires <= time.GetUtcNow())
        {
            Remove(oldest);
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _entries.Remove(node.Value.Key);
        _oldestFirst.Remove(node);
    }

    private sealed record Entry(string Key, object Owner, T Value, DateTimeOffset Expires);
}
