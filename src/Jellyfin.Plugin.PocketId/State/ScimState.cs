using System.Collections.Immutable;
using System.Text.Json;

namespace Jellyfin.Plugin.PocketId.State;

/// <summary>The SCIM token and what Pocket ID sent. All of it belongs to the issuer in the settings.</summary>
public sealed record ScimState
{
    /// <summary>Gets the state while SCIM is off.</summary>
    public static ScimState Empty { get; } = new() { Users = [], Groups = [] };

    /// <summary>Gets the SHA-256 hash of the token, or null while SCIM is off.</summary>
    public string? TokenHash { get; init; }

    /// <summary>Gets when the token was made.</summary>
    public DateTimeOffset? TokenCreatedAt { get; init; }

    /// <summary>Gets the people Pocket ID sent and has not deleted.</summary>
    public required ImmutableArray<ScimUser> Users { get; init; }

    /// <summary>Gets the groups Pocket ID sent and has not deleted.</summary>
    public required ImmutableArray<ScimGroup> Groups { get; init; }

    /// <summary>Gets when Pocket ID last made a request that succeeded, to about a minute.</summary>
    public DateTimeOffset? LastContactAt { get; init; }

    /// <summary>Gets the last thing that went wrong.</summary>
    public ScimFailure? LastFailure { get; init; }
}

/// <summary>A person as Pocket ID sent them.</summary>
public sealed record ScimUser
{
    /// <summary>Gets the person. The subject is also the SCIM <c>id</c>.</summary>
    public required PersonKey Person { get; init; }

    /// <summary>Gets a value indicating whether the person is enabled in Pocket ID. Replaces the value in <see cref="Data"/>.</summary>
    public required bool Active { get; init; }

    /// <summary>Gets a value indicating whether Pocket ID has said that the person is in the configured group.</summary>
    public bool InGroup { get; init; }

    /// <summary>Gets the resource as it was sent, without <c>id</c> and <c>meta</c>.</summary>
    public required JsonElement Data { get; init; }

    /// <summary>Gets when Pocket ID last sent the person, to about a day.</summary>
    public required DateTimeOffset SeenAt { get; init; }

    /// <summary>Gets the Pocket ID username.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Username => Data.TryGetProperty("userName", out var name) ? name.GetString() : null;
}

/// <summary>A group as Pocket ID sent it.</summary>
public sealed record ScimGroup
{
    /// <summary>Gets the Pocket ID group ID, which is also the SCIM <c>id</c>.</summary>
    public required string Id { get; init; }

    /// <summary>Gets the name people see. It is not the name in ID tokens, and it is not unique.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Gets the members' IDs. Empty for the configured group, whose members are in <see cref="ScimUser.InGroup"/>.</summary>
    public required ImmutableArray<string> Members { get; init; }
}

/// <summary>What went wrong with SCIM.</summary>
public enum ScimProblem
{
    /// <summary>The plugin could not do what was asked. The log has details.</summary>
    Failed,

    /// <summary>Pocket ID sent something that the plugin does not understand.</summary>
    BadRequest,

    /// <summary>Someone in the group has to wait for an administrator.</summary>
    SomeoneWaits,

    /// <summary>Pocket ID syncs users without groups, so the plugin cannot see who is in the group.</summary>
    GroupsNotSent,

    /// <summary>The configured group was deleted, or the Pocket ID client no longer allows it.</summary>
    GroupRemoved,

    /// <summary>There are more people, groups or data than the plugin keeps.</summary>
    TooMany,
}

/// <summary>Something that went wrong with SCIM.</summary>
/// <param name="Problem">What.</param>
/// <param name="At">When.</param>
public sealed record ScimFailure(ScimProblem Problem, DateTimeOffset At);
