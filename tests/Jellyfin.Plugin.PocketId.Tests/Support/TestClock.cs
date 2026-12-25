namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>A clock that a test can move forward.</summary>
internal sealed class TestClock : TimeProvider
{
    private TimeSpan _ahead;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _ahead;

    public void Advance(TimeSpan time) => _ahead += time;
}
