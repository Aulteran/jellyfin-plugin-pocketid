using System.Collections.Concurrent;

namespace Jellyfin.Plugin.PocketId.Probe;

/// <summary>What the probe received, kept in memory for the test to read.</summary>
/// <param name="Kind">password, bearer, scim or logout.</param>
/// <param name="Target">Method and path, or the username.</param>
/// <param name="Authorization">The Authorization header.</param>
/// <param name="ContentType">The Content-Type header.</param>
/// <param name="Body">The body or logout token.</param>
public sealed record ProbeRecord(string Kind, string Target, string? Authorization, string? ContentType, string? Body);

/// <summary>Holds the records. Lab only: it keeps tokens in memory.</summary>
public static class ProbeRecords
{
    private static readonly ConcurrentQueue<ProbeRecord> Records = new();

    /// <summary>Gets everything received so far.</summary>
    public static IReadOnlyCollection<ProbeRecord> All => Records;

    /// <summary>Adds a record.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="target">The target.</param>
    /// <param name="authorization">The Authorization header.</param>
    /// <param name="contentType">The Content-Type header.</param>
    /// <param name="body">The body.</param>
    public static void Add(string kind, string target, string? authorization, string? contentType, string? body) =>
        Records.Enqueue(new ProbeRecord(kind, target, authorization, contentType, body));
}
