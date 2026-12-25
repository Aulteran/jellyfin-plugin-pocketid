using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.State;

/// <summary>Whether the stored state can be used.</summary>
public enum StoreCondition
{
    /// <summary>The state is loaded, or nothing has been stored yet.</summary>
    Ready,

    /// <summary>The file is damaged, or it is gone while its backup is still there.</summary>
    Damaged,

    /// <summary>A newer version of the plugin wrote the file.</summary>
    NewerVersion,

    /// <summary>The file exists but could not be read.</summary>
    Unreadable,
}

/// <summary>The stored state cannot be used, so nothing that depends on it may go on.</summary>
/// <param name="condition">Why.</param>
public sealed class StoreUnavailableException(StoreCondition condition)
    : InvalidOperationException($"The Pocket ID plugin's stored data cannot be used: {condition}.");

/// <summary>
/// Keeps <see cref="PocketIdState"/> in one private file. If the file cannot be trusted the store
/// refuses to work: starting empty would silently break every link.
/// </summary>
public sealed class StateStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    private readonly Lock _lock = new();
    private readonly string _file;
    private readonly string _backup;
    private volatile PocketIdState _state = PocketIdState.Empty;

    /// <summary>Initializes a new instance of the <see cref="StateStore"/> class and loads the file.</summary>
    /// <param name="folder">The plugin's private folder.</param>
    /// <param name="logger">The logger.</param>
    public StateStore(string folder, ILogger<StateStore> logger)
    {
        _file = Path.Combine(folder, "state.json");
        _backup = _file + ".bak";
        Condition = Load();
        if (Condition != StoreCondition.Ready)
        {
            Log.StoreUnavailable(logger, _file, Condition);
        }
    }

    /// <summary>Gets whether the store works. It does not change while Jellyfin runs.</summary>
    public StoreCondition Condition { get; }

    /// <summary>Gets the current state.</summary>
    /// <exception cref="StoreUnavailableException">The file cannot be trusted.</exception>
    public PocketIdState Current =>
        Condition == StoreCondition.Ready ? _state : throw new StoreUnavailableException(Condition);

    /// <summary>Changes the state. It is on disk when this returns; if writing fails, nothing changes.</summary>
    /// <param name="change">Makes the new state from the current one.</param>
    /// <exception cref="StoreUnavailableException">The file cannot be trusted.</exception>
    /// <exception cref="InvalidOperationException">The new state breaks a rule.</exception>
    public void Update(Func<PocketIdState, PocketIdState> change)
    {
        lock (_lock)
        {
            var next = change(Current);
            if (next.FindBrokenRule() is { } broken)
            {
                throw new InvalidOperationException($"Refused to save: {broken}.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    Path.GetDirectoryName(_file)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            if (File.Exists(_file))
            {
                Replace(_backup, File.ReadAllBytes(_file));
            }

            Replace(_file, JsonSerializer.SerializeToUtf8Bytes(next, Json));
            _state = next;
        }
    }

    private static void Replace(string target, byte[] content)
    {
        var temporary = target + ".tmp";
        // Deleted first, so that an old file's permissions are not kept.
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, target, overwrite: true);
    }

    /// <summary>
    /// Version 1 had no SCIM, version 2 no password setting and version 3 no pictures. The file itself stays as it is until
    /// the next change, which also makes it the backup.
    /// </summary>
    private static byte[] Upgrade(byte[] content, int version)
    {
        var root = JsonNode.Parse(content)!.AsObject();
        root[nameof(PocketIdState.SchemaVersion)] = PocketIdState.CurrentSchemaVersion;
        if (version == 1)
        {
            root.Add(nameof(PocketIdState.Scim), JsonSerializer.SerializeToNode(ScimState.Empty, Json));
        }

        root.Add(nameof(PocketIdState.Pictures), new JsonArray());
        if (version >= 3)
        {
            return JsonSerializer.SerializeToUtf8Bytes(root);
        }

        root.Add(nameof(PocketIdState.Passwords), JsonSerializer.SerializeToNode(PasswordState.Empty, Json));
        foreach (var link in (root[nameof(PocketIdState.Links)] as JsonArray ?? []).OfType<JsonObject>())
        {
            // Nothing used either. Unlinked accounts can be refused too, so the provider has its own record now.
            link.Remove("PreviousPasswordProviderId");
            if (version == 1)
            {
                link.Remove("ScimUser");
            }
        }

        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private StoreCondition Load()
    {
        try
        {
            if (!File.Exists(_file))
            {
                return File.Exists(_backup) ? StoreCondition.Damaged : StoreCondition.Ready;
            }

            var content = File.ReadAllBytes(_file);
            using (var document = JsonDocument.Parse(content))
            {
                if (!document.RootElement.TryGetProperty(nameof(PocketIdState.SchemaVersion), out var version)
                    || !version.TryGetInt32(out var number) || number < 1)
                {
                    return StoreCondition.Damaged;
                }

                if (number > PocketIdState.CurrentSchemaVersion)
                {
                    return StoreCondition.NewerVersion;
                }

                if (number < PocketIdState.CurrentSchemaVersion)
                {
                    content = Upgrade(content, number);
                }
            }

            var state = JsonSerializer.Deserialize<PocketIdState>(content, Json);
            if (state is null || state.FindBrokenRule() is not null)
            {
                return StoreCondition.Damaged;
            }

            _state = state;
            return StoreCondition.Ready;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return StoreCondition.Unreadable;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return StoreCondition.Damaged;
        }
    }
}
