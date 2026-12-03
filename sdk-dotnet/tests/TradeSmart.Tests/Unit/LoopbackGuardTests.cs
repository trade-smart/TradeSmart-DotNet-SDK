using System.Net;
using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class LoopbackGuardTests
{
    [Theory]
    [InlineData("https://example.com/", "example.com")]
    [InlineData("wss://ws.example.com/socket", "ws.example.com")]
    [InlineData("http://10.0.0.1:8080/", "10.0.0.1")]
    public void CheckedUriRefusesANonLoopbackHost(string url, string host)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => LoopbackGuard.CheckedUri(url));

        Assert.Equal($"network is blocked in tests: {host}", error.Message);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5000/")]
    [InlineData("http://localhost:5000/")]
    [InlineData("ws://[::1]:5000/")]
    public void CheckedUriAcceptsALoopbackHost(string url)
    {
        Uri uri = LoopbackGuard.CheckedUri(url);

        Assert.Equal(new Uri(url), uri);
    }

    [Fact]
    public async Task ARealRequestToTheInternetFailsInDocker()
    {
        // The Docker test services run with network_mode: none; elsewhere (an IDE, CI on Windows or
        // macOS) the CheckedUri guard above is what keeps tests off the network.
        Assert.SkipUnless(File.Exists("/.dockerenv"), "runs only in the Docker test services");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        await Assert.ThrowsAnyAsync<HttpRequestException>(
            () => client.GetAsync(new Uri("https://example.com/"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ARequestToALoopbackListenerSucceeds()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = ServeOneResponseAsync(listener, cancellationToken);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        using HttpResponseMessage response = await client.GetAsync(
            LoopbackGuard.CheckedUri($"http://127.0.0.1:{port}/"), cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(cancellationToken));
        await server;
    }

    private static async Task ServeOneResponseAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using TcpClient connection = await listener.AcceptTcpClientAsync(cancellationToken);
        NetworkStream stream = connection.GetStream();
        var request = new StringBuilder();
        byte[] buffer = new byte[1024];
        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            int read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                break;
            }

            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        byte[] response = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
        await stream.WriteAsync(response, cancellationToken);
    }
}
