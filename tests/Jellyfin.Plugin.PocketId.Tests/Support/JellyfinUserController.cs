using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.Passwords;
using Jellyfin.Plugin.PocketId.Tests.Support;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Stands in for Jellyfin's controller of the same name, through which administrators change users and people sign in with
/// a password. The names of the actions and their parameters are Jellyfin's.
/// </summary>
[Route("Users")]
public sealed class UserController : ControllerBase
{
    private FakeJellyfin Fake => HttpContext.RequestServices.GetRequiredService<FakeJellyfin>();

    [HttpPost("{userId}/Policy")]
    public ActionResult UpdateUserPolicy([FromRoute] Guid userId, [FromBody] UserPolicy newPolicy)
    {
        Fake.Change(userId, u => u with
        {
            IsAdministrator = newPolicy.IsAdministrator,
            IsDisabled = newPolicy.IsDisabled,
            PasswordProviderId = newPolicy.AuthenticationProviderId,
        });
        return NoContent();
    }

    [HttpDelete("{userId}")]
    public ActionResult DeleteUser([FromRoute] Guid userId)
    {
        Fake.Delete(userId);
        return NoContent();
    }

    [HttpPost("New")]
    public ActionResult CreateUserByName([FromQuery] string name, [FromQuery] bool password) =>
        Ok(Fake.Add(name, password: password).Id);

    [HttpPost("AuthenticateByName")]
    public ActionResult AuthenticateUserByName([FromBody] AuthenticateUserByName request) =>
        Authenticate(Fake.FindByName(request.Username));

    [HttpPost("{userId}/Authenticate")]
    public ActionResult AuthenticateUser([FromRoute] Guid userId) => Authenticate(Fake.Find(userId));

    [HttpPost("ForgotPassword")]
    public ActionResult ForgotPassword([FromBody] ForgotPasswordDto request) => Ok(request.EnteredUsername.Length);

    private ActionResult Authenticate(JellyfinUser? user) =>
        user?.PasswordProviderId == RefusingAuthenticationProvider.JellyfinId ? Ok() : Unauthorized();
}

/// <summary>What people send to sign in with a password.</summary>
public sealed record AuthenticateUserByName(string Username);

/// <summary>What people send who have forgotten their password.</summary>
public sealed record ForgotPasswordDto(string EnteredUsername);
