using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.PocketId.Tests.Support;

/// <summary>
/// An answer that never ends. It sends some bytes, more than the reader may take, and then nothing more, but stays open.
/// Whoever wants to read it to the end waits until their time is up. Only whoever counts while reading can say why they stopped.
/// </summary>
/// <remarks>
/// Counting what a server sends would not do: after the reader has gone, a server can go on "sending" for a moment
/// without anybody taking it, and on a busy computer that is a lot.
/// </remarks>
internal static class EndlessAnswer
{
    public static Func<HttpContext, Task> After(int bytes, string? type = null, byte[]? start = null) => async context =>
    {
        context.Response.ContentType = type;
        var content = new byte[bytes];
        start?.CopyTo(content, 0);
        await context.Response.Body.WriteAsync(content, context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
        await Task.Delay(Timeout.Infinite, context.RequestAborted);
    };
}
