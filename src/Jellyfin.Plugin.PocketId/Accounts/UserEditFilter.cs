using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>
/// Runs <see cref="AccountService.ObserveAsync"/> after Jellyfin has saved a change to a user. Jellyfin 12.0 has no event
/// for a changed policy (12.4 has one). It runs around every action of Jellyfin, so it does nothing else and never throws.
/// </summary>
internal sealed class UserEditFilter : IAsyncActionFilter
{
    private const string Controller = "Jellyfin.Api.Controllers.UserController";

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        await next().ConfigureAwait(false);
        if (context.ActionDescriptor is not ControllerActionDescriptor action || !IsUserEdit(context.HttpContext.Request.Method, action))
        {
            return;
        }

        var services = context.HttpContext.RequestServices;
        try
        {
            await services.GetRequiredService<AccountService>().ObserveAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Log.ObserveFailed(services.GetRequiredService<ILogger<UserEditFilter>>(), exception);
        }
    }

    private static bool IsUserEdit(string method, ControllerActionDescriptor action) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)
        && action.ControllerTypeInfo.FullName == Controller
        // Signing in changes no setting, and is frequent.
        && !action.ActionName.StartsWith("Authenticate", StringComparison.Ordinal);
}
