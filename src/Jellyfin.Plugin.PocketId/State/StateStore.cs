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

    /// <summary>The file could not be read, or it is not certain that there is none.</summary>
    Unreadable,

    /// <summary>While Jellyfin was running, somebody else changed the file, took it away or put one there.</summary>
    ChangedOutside,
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
    private readonly ILogger _logger;
    private volatile StoreCondition _condition;
    private volatile PocketIdState _state = PocketIdState.Empty;

    // What the file holds as far as this knows, or null for no file.
    private byte[]? _content;

    /// <summary>Initializes a new instance of the <see cref="StateStore"/> class and loads the file.</summary>
    /// <param name="folder">The plugin's private folder.</param>
    /// <param name="logger">The logger.</param>
    public StateStore(string folder, ILogger<StateStore> logger)
    {
        _file = Path.Combine(folder, "state.json");
        _backup = _file + ".bak";
        _logger = logger;
        SetCondition(Load());
    }

    /// <summary>Gets whether the store works. Once it does not, only a restart of Jellyfin helps.</summary>
    public StoreCondition Condition => _condition;

    /// <summary>Gets the current state.</summary>
    /// <exception cref="StoreUnavailableException">The file cannot be trusted.</exception>
    public PocketIdState Current =>
        Condition == StoreCondition.Ready ? _state : throw new StoreUnavailableException(Condition);

    /// <summary>Gets the size of the file in bytes.</summary>
    public int Size => _content?.Length ?? 0;

    /// <summary>
    /// Changes the state. It is on disk when this returns; if writing fails, nothing changes. A change to the
    /// same content writes nothing.
    /// </summary>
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

            var content = JsonSerializer.SerializeToUtf8Bytes(next, Json);
            if (content.AsSpan().SequenceEqual(_content))
            {
                return;
            }

            // The folder can come, go or be replaced while Jellyfin runs, for example when its disk does. What is there now
            // may be the real data, so it is not overwritten with what this has in memory.
            var there = ReadIfAny(_file);
            if (!there.AsSpan().SequenceEqual(_content) || there is null != _content is null
                || (there is null && ReadIfAny(_backup) is not null))
            {
                SetCondition(StoreCondition.ChangedOutside);
                throw new StoreUnavailableException(Condition);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    Path.GetDirectoryName(_file)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            if (there is not null)
            {
                Replace(_backup, there);
            }

            Replace(_file, content);
            _content = content;
            _state = next;
        }
    }

    /// <summary>
    /// Reads a file, or returns null if there is certainly none. <c>File.Exists</c> also says no if the folder may not be
    /// read, and a link to something that is missing looks like no file.
    /// </summary>
    private static byte[]? ReadIfAny(string file)
    {
        try
        {
            return File.ReadAllBytes(file);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new FileInfo(file).LinkTarget is null && new DirectoryInfo(Path.GetDirectoryName(file)!).LinkTarget is null
                ? null
                : throw new IOException("A link leads to nothing.", exception);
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

    private void SetCondition(StoreCondition condition)
    {
        _condition = condition;
        if (condition != StoreCondition.Ready)
        {
            Log.StoreUnavailable(_logger, _file, condition);
        }
    }

    private StoreCondition Load()
    {
        try
        {
            if (ReadIfAny(_file) is not { } content)
            {
                return ReadIfAny(_backup) is null ? StoreCondition.Ready : StoreCondition.Damaged;
            }

            _content = content;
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
