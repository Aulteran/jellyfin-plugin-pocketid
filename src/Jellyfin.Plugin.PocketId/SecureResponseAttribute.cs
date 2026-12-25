using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.PocketId;

/// <summary>Sets headers that keep answers out of caches, frames and referrers.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class SecureResponseAttribute : ActionFilterAttribute
{
    /// <inheritdoc />
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var headers = context.HttpContext.Response.Headers;
        headers.CacheControl = "no-store";
        headers.Pragma = "no-cache";
        headers["Referrer-Policy"] = "no-referrer";
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
    }
}
