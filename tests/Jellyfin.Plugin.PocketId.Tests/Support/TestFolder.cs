using Jellyfin.Plugin.PocketId.State;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>A folder of its own for one test, deleted afterwards.</summary>
internal sealed class TestFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("pocketid-tests-").FullName;

    public string StateFile => System.IO.Path.Combine(Path, "state.json");

    /// <summary>Opens the store again, as after a restart.</summary>
    public StateStore OpenStore() => new(Path, NullLogger<StateStore>.Instance);

    /// <summary>Makes every write fail until <see cref="AllowWrites"/>: the temporary file cannot be made.</summary>
    public void FailWrites() => Directory.CreateDirectory(StateFile + ".tmp");

    public void AllowWrites() => Directory.Delete(StateFile + ".tmp");

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
