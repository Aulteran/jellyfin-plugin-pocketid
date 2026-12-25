using System.Globalization;
using System.Text.Json.Nodes;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Scim;

/// <summary>
/// The addresses Pocket ID calls. Jellyfin knows nothing about the token, so for Jellyfin the actions are
/// open; <see cref="ScimTokenAttribute"/> guards all of them.
/// </summary>
/// <param name="scim">SCIM.</param>
/// <param name="logger">The logger.</param>
[Route("PocketId/scim/v2")]
[ScimToken]
public sealed class ScimController(ScimService scim, ILogger<ScimController> logger) : ControllerBase
{
    /// <summary>Lists users.</summary>
    /// <returns>A page.</returns>
    [HttpGet("Users")]
    [AllowAnonymous]
    public Task<IActionResult> ListUsers() => RunAsync(async () =>
    {
        RefuseFilter();
        return List(await scim.ListUsersAsync(Number("startIndex"), Number("count")).ConfigureAwait(false));
    });

    /// <summary>Gets a user.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The user.</returns>
    [HttpGet("Users/{id}")]
    [AllowAnonymous]
    public Task<IActionResult> GetUser(string id) => RunAsync(() => Done(new ScimResult(200, scim.GetUser(id))));

    /// <summary>Creates a user.</summary>
    /// <returns>The user.</returns>
    [HttpPost("Users")]
    [AllowAnonymous]
    [RequestSizeLimit(ScimParser.UserLimit)]
    public Task<IActionResult> CreateUser() => RunAsync(async () => Created(
        await scim.CreateUserAsync(await ScimParser.ReadUserAsync(Request).ConfigureAwait(false)).ConfigureAwait(false)));

    /// <summary>Replaces a user.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The user.</returns>
    [HttpPut("Users/{id}")]
    [AllowAnonymous]
    [RequestSizeLimit(ScimParser.UserLimit)]
    public Task<IActionResult> ReplaceUser(string id) => RunAsync(async () => new ScimResult(200, await scim.ReplaceUserAsync(
        id, await ScimParser.ReadUserAsync(Request).ConfigureAwait(false)).ConfigureAwait(false)));

    /// <summary>Removes a user's access.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>Nothing.</returns>
    [HttpDelete("Users/{id}")]
    [AllowAnonymous]
    public Task<IActionResult> DeleteUser(string id) => RunAsync(async () =>
    {
        await scim.DeleteUserAsync(id).ConfigureAwait(false);
        return new ScimResult(204);
    });

    /// <summary>Lists groups.</summary>
    /// <returns>A page.</returns>
    [HttpGet("Groups")]
    [AllowAnonymous]
    public Task<IActionResult> ListGroups() => RunAsync(() =>
    {
        RefuseFilter();
        return Done(List(scim.ListGroups(Number("startIndex"), Number("count"))));
    });

    /// <summary>Gets a group.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The group.</returns>
    [HttpGet("Groups/{id}")]
    [AllowAnonymous]
    public Task<IActionResult> GetGroup(string id) => RunAsync(() => Done(new ScimResult(200, scim.GetGroup(id))));

    /// <summary>Creates a group.</summary>
    /// <returns>The group.</returns>
    [HttpPost("Groups")]
    [AllowAnonymous]
    [RequestSizeLimit(ScimParser.GroupLimit)]
    public Task<IActionResult> CreateGroup() => RunAsync(async () => Created(
        await scim.CreateGroupAsync(await ScimParser.ReadGroupAsync(Request).ConfigureAwait(false)).ConfigureAwait(false)));

    /// <summary>Replaces a group.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The group.</returns>
    [HttpPut("Groups/{id}")]
    [AllowAnonymous]
    [RequestSizeLimit(ScimParser.GroupLimit)]
    public Task<IActionResult> ReplaceGroup(string id) => RunAsync(async () => new ScimResult(200, await scim.ReplaceGroupAsync(
        id, await ScimParser.ReadGroupAsync(Request).ConfigureAwait(false)).ConfigureAwait(false)));

    /// <summary>Removes a group.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>Nothing.</returns>
    [HttpDelete("Groups/{id}")]
    [AllowAnonymous]
    public Task<IActionResult> DeleteGroup(string id) => RunAsync(async () =>
    {
        await scim.DeleteGroupAsync(id).ConfigureAwait(false);
        return new ScimResult(204);
    });

    private static Task<IActionResult> Done(IActionResult result) => Task.FromResult(result);

    private static ScimResult Created((JsonObject Resource, bool IsNew) result) => new(
        result.IsNew ? 201 : 200, result.Resource, result.Resource["meta"]!["location"]!.GetValue<string>());

    private static ScimResult List(ScimPage page) => new(200, new JsonObject
    {
        ["schemas"] = new JsonArray("urn:ietf:params:scim:api:messages:2.0:ListResponse"),
        ["totalResults"] = page.Total,
        ["startIndex"] = page.StartIndex,
        ["itemsPerPage"] = page.Resources.Count,
        ["Resources"] = new JsonArray([.. page.Resources]),
    });

    private int? Number(string name) => Request.Query[name] switch
    {
        [] => null,
        [{ } text] when int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) => number,
        _ => throw ScimException.Invalid($"{name} must be a whole number."),
    };

    // Ignoring a filter would answer with people nobody asked for.
    private void RefuseFilter()
    {
        if (Request.Query.ContainsKey("filter"))
        {
            throw new ScimException(400, "invalidFilter", "Filters are not supported.");
        }
    }

    /// <summary>
    /// Turns every problem into a SCIM error. A list must never be empty or short because something failed: Pocket ID
    /// would act on it.
    /// </summary>
    private async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            var result = await action().ConfigureAwait(false);
            scim.RecordContact();
            return result;
        }
        catch (StoreUnavailableException)
        {
            return ScimResult.Error(503, null, "The service is not available.");
        }
        catch (ScimException exception)
        {
            // Pocket ID deletes what is gone already, and that is fine.
            if (exception.Status != StatusCodes.Status404NotFound)
            {
                Log.ScimRefused(logger, exception.Problem, exception.Status);
                Record(exception.Problem);
            }

            return ScimResult.Error(exception.Status, exception.ScimType, exception.Message);
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception exception)
        {
            Log.ScimFailed(logger, exception);
            Record(ScimProblem.Failed);
            return ScimResult.Error(500, null, "The service could not do this.");
        }
    }

    private void Record(ScimProblem problem)
    {
        try
        {
            scim.RecordFailure(problem);
        }
        catch (Exception exception)
        {
            Log.ScimFailed(logger, exception);
        }
    }
}
