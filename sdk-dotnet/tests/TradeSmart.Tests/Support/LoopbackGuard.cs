using System.Net;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// The one checked factory for test URLs: tests that point a client or stream at a server build the
/// URL here, so a test can never reach a non-loopback host, even outside Docker.
/// </summary>
internal static class LoopbackGuard
{
    public static Uri CheckedUri(string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (!IsLoopback(uri))
        {
            throw new InvalidOperationException($"network is blocked in tests: {uri.IdnHost}");
        }

        return uri;
    }

    private static bool IsLoopback(Uri uri)
    {
        if (string.Equals(uri.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(uri.IdnHost, out IPAddress? address) && IPAddress.IsLoopback(address);
    }
}
