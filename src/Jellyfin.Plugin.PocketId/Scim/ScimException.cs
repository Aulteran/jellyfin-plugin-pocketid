using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.Scim;

/// <summary>An answer that is not a success. The words are fixed and never repeat what was sent.</summary>
/// <param name="status">The HTTP status.</param>
/// <param name="scimType">SCIM's word for the error, or null where it has none.</param>
/// <param name="detail">What is wrong.</param>
/// <param name="problem">What to show to the administrator.</param>
public sealed class ScimException(int status, string? scimType, string detail, ScimProblem problem = ScimProblem.BadRequest)
    : Exception(detail)
{
    /// <summary>Gets the HTTP status.</summary>
    public int Status { get; } = status;

    /// <summary>Gets SCIM's word for the error.</summary>
    public string? ScimType { get; } = scimType;

    /// <summary>Gets what to show to the administrator.</summary>
    public ScimProblem Problem { get; } = problem;

    /// <summary>Makes the exception for a body that breaks a rule.</summary>
    /// <param name="detail">The rule.</param>
    /// <returns>The exception.</returns>
    public static ScimException Invalid(string detail) => new(400, "invalidValue", detail);

    /// <summary>Makes the exception for an unknown address.</summary>
    /// <returns>The exception.</returns>
    public static ScimException NotFound() => new(404, null, "There is no such resource.");
}
