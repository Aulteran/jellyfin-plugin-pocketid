using System.Net;
using System.Net.Sockets;

namespace Jellyfin.Plugin.PocketId.Testing;

/// <summary>Starts servers on a free port of both 127.0.0.1 and ::1.</summary>
/// <remarks>
/// "localhost" is both, and clients try ::1 first. If only 127.0.0.1 listened, the system could give the client the very
/// port it connects to as its own. TCP allows that: the client is then connected to itself, reads its own request as the
/// answer and fails. It is rare (twice in 2.4 million tries), and a test cannot tell it from a broken server.
/// </remarks>
public static class LocalPort
{
    /// <summary>Starts a server.</summary>
    /// <param name="start">Starts it at the given address.</param>
    /// <returns>The address.</returns>
    public static async Task<string> StartAsync(Func<string, Task> start)
    {
        for (var attempt = 1; ; attempt++)
        {
            int port;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            try
            {
                // For this name the server listens on both.
                var address = $"http://localhost:{port}";
                await start(address);
                return address;
            }
            catch (IOException) when (attempt < 10)
            {
                // Someone else has taken the port, on one of the two.
            }
        }
    }
}
