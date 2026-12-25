using Jellyfin.Plugin.PocketId.SignIn;
using MediaBrowser.Model.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId.Accounts;

/// <summary>
/// Watches the actions of Jellyfin that change a user or check a password. Jellyfin 12.0 has no event for a changed policy
/// (12.4 has one), and none that comes early enough. This runs around every action of Jellyfin, so for the others it does
/// nothing, and it never throws.
/// </summary>
internal sealed class UserEditFilter : IAsyncActionFilter
{
    private const string Controller = "Jellyfin.Api.Controllers.UserController";

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var method = context.HttpContext.Request.Method;
        if (context.ActionDescriptor is not ControllerActionDescriptor action || action.ControllerTypeInfo.FullName != Controller
            || HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var services = context.HttpContext.RequestServices;
        var isSignIn = action.ActionName.StartsWith("Authenticate", StringComparison.Ordinal);
        if (isSignIn || action.ActionName.StartsWith("ForgotPassword", StringComparison.Ordinal))
        {
            // Not even to ask whether the password is right: Jellyfin's answer could come after the account is ready. And a
            // forgotten password makes Jellyfin save a copy of the user, which would undo what happened to it since.
            await TryAsync(services, accounts =>
            {
                if (accounts.IsUnfinished(FindUser(context.ActionArguments)))
                {
                    context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
                }

                return Task.CompletedTask;
            }).ConfigureAwait(false);
            if (context.Result is not null)
            {
                return;
            }
        }

        if (isSignIn)
        {
            // An account can be new, or Jellyfin can have saved an older copy of it. Then its password is not refused yet.
            // If that does not work either, the password is refused here.
            await TryAsync(services, async accounts =>
            {
                if (!await accounts.ApplyPasswordsAsync().ConfigureAwait(false) && accounts.IsPasswordStillOpen(FindUser(context.ActionArguments)))
                {
                    context.Result = new StatusCodeResult(StatusCodes.Status403Forbidden);
                }
            }).ConfigureAwait(false);
            if (context.Result is null)
            {
                await next().ConfigureAwait(false);
            }

            return;
        }

        var isStopped = false;
        await TryAsync(services, accounts =>
        {
            isStopped = IsAgainstRecovery(accounts, context.ActionArguments, method);
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        if (isStopped)
        {
            Log.RecoveryAdminProtected(services.GetRequiredService<ILogger<UserEditFilter>>());
            var refusal = Refusal.RecoveryAdminNeeded;
            context.Result = new ObjectResult(new RefusalResponse
            {
                Error = refusal.Code, Title = refusal.Title, Message = refusal.Message,
            }) { StatusCode = refusal.Status };
            return;
        }

        await next().ConfigureAwait(false);
        await TryAsync(services, accounts => accounts.ObserveAsync()).ConfigureAwait(false);
        await TryAsync(services, accounts => accounts.ApplyPasswordsAsync()).ConfigureAwait(false);
    }

    /// <summary>Finds who it is about: the ID in the address, or the name in the body, whose type is not in a package.</summary>
    private static object? FindUser(IDictionary<string, object?> arguments) =>
        arguments.TryGetValue("userId", out var id) ? id
            : arguments.Values.Select(v => (v?.GetType().GetProperty("Username") ?? v?.GetType().GetProperty("EnteredUsername"))?.GetValue(v))
                .FirstOrDefault(n => n is not null);

    private static bool IsAgainstRecovery(AccountService accounts, IDictionary<string, object?> arguments, string method)
    {
        if (!arguments.TryGetValue("userId", out var value) || value is not Guid userId)
        {
            return false;
        }

        var policy = arguments.Values.OfType<UserPolicy>().FirstOrDefault();
        return (policy is not null || HttpMethods.IsDelete(method)) && accounts.WouldLoseRecovery(
            userId, policy is null ? null : (policy.IsAdministrator, policy.IsDisabled, policy.AuthenticationProviderId));
    }

    private static async Task TryAsync(IServiceProvider services, Func<AccountService, Task> action)
    {
        try
        {
            await action(services.GetRequiredService<AccountService>()).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Log.ObserveFailed(services.GetRequiredService<ILogger<UserEditFilter>>(), exception);
        }
    }
}
