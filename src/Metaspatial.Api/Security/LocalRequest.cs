using System.Net;

namespace Metaspatial.Api.Security;

/// <summary>
/// True only for a browser on this machine talking to this machine: loopback connection, no forwarding proxy in between,
/// and a localhost Host (and Origin, when sent). A dev server exposed on the network forwards from loopback, but keeps the
/// network Host and Origin, so it is not treated as local.
/// </summary>
public static class LocalRequest
{
    public static bool Is(HttpContext http)
    {
        var remote = http.Connection.RemoteIpAddress;
        if (remote is null || !IPAddress.IsLoopback(remote)) return false;
        if (http.Request.Headers.ContainsKey("X-Forwarded-For") || http.Request.Headers.ContainsKey("Forwarded")) return false;
        if (!IsLocalHost(http.Request.Host.Host)) return false;
        var origin = http.Request.Headers.Origin.ToString();
        return origin.Length == 0 || (Uri.TryCreate(origin, UriKind.Absolute, out var o) && IsLocalHost(o.Host));
    }

    private static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host is "127.0.0.1" or "[::1]" or "::1";
}
