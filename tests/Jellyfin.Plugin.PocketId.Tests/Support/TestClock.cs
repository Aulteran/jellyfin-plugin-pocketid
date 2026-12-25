using System.Collections.Concurrent;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>A clock that a test can move forward, and on which waiting takes no time.</summary>
internal sealed class TestClock : TimeProvider
{
    private readonly ConcurrentBag<(ITimer Timer, DateTimeOffset Due)> _held = [];
    private TimeSpan _ahead;

    /// <summary>Gets or sets whether waiting ends only when the test moves the clock.</summary>
    public bool HoldsTimers { get; set; }

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _ahead;

    public ConcurrentQueue<TimeSpan> Waits { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Enqueue(dueTime);
        if (!HoldsTimers)
        {
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }

        var timer = base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        _held.Add((timer, GetUtcNow() + dueTime));
        return timer;
    }

    public void Advance(TimeSpan time)
    {
        _ahead += time;
        foreach (var (timer, _) in _held.Where(t => t.Due <= GetUtcNow()))
        {
            timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }
}
