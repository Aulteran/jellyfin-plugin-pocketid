using Jellyfin.Plugin.PocketId.Tests.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Api.Controllers;

/// <summary>Stands in for Jellyfin's controller of the same name, through which administrators change users.</summary>
[Route("Users")]
public sealed class UserController : ControllerBase
{
    [HttpPost("{userId}/Policy")]
    public ActionResult UpdateUserPolicy(Guid userId, [FromQuery] bool disabled)
    {
        HttpContext.RequestServices.GetRequiredService<FakeJellyfin>().Change(userId, u => u with { IsDisabled = disabled });
        return NoContent();
    }
}
