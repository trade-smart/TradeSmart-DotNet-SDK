using System.Net.Sockets;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;
using TlsAuthenticationException = System.Security.Authentication.AuthenticationException;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The exception → failure-kind table at the top of <c>FailureKinds.cs</c>, row by row, and the SDK exception each kind
/// becomes (contract §5.1, §5.2; <c>transport_failures.json</c>).
/// </summary>
public sealed class FailureKindsTests
{
    private const string Endpoint = "PlaceOrder";

    public static TheoryData<string, string> Rows() => new()
    {
        // The SDK's own waits.
        { "permit wait TimeoutException (pool)", nameof(FailureKind.PoolTimeout) },
        { "read deadline TimeoutException", nameof(FailureKind.ReadTimeout) },

        // Cancellation.
        { "connect timeout: OperationCanceledException <- TimeoutException", nameof(FailureKind.ConnectTimeout) },
        { "caller's cancellation: TaskCanceledException", nameof(FailureKind.Cancelled) },
        { "caller's cancellation: OperationCanceledException <- IOException", nameof(FailureKind.Cancelled) },

        // HttpRequestException by its HttpRequestError.
        { "HttpRequestError.NameResolutionError", nameof(FailureKind.ConnectError) },
        { "HttpRequestError.ConnectionError <- SocketException refused", nameof(FailureKind.ConnectError) },
        { "HttpRequestError.SecureConnectionError <- AuthenticationException", nameof(FailureKind.ConnectError) },
        { "HttpRequestError.ProxyTunnelError", nameof(FailureKind.ConnectError) },
        { "HttpRequestError.InvalidResponse", nameof(FailureKind.RemoteProtocolError) },
        { "HttpRequestError.HttpProtocolError", nameof(FailureKind.RemoteProtocolError) },
        { "HttpRequestError.ConfigurationLimitExceeded", nameof(FailureKind.RemoteProtocolError) },
        { "HttpRequestError.ResponseEnded <- HttpIOException", nameof(FailureKind.ConnectionReset) },
        { "HttpRequestError.Unknown <- IOException <- SocketException reset", nameof(FailureKind.ConnectionReset) },
        { "HttpRequestError.Unknown <- HttpIOException InvalidResponse", nameof(FailureKind.RemoteProtocolError) },
        { "HttpRequestError.Unknown <- HttpIOException ResponseEnded", nameof(FailureKind.ConnectionReset) },
        { "HttpRequestError.Unknown <- SocketException refused", nameof(FailureKind.ConnectionReset) },
        { "HttpRequestError.Unknown <- AuthenticationException", nameof(FailureKind.Network) },
        { "HttpRequestError.Unknown <- DecoderFallbackException", nameof(FailureKind.DecodingError) },
        { "HttpRequestError.Unknown <- InvalidOperationException (write-once body re-sent)", nameof(FailureKind.HookException) },
        { "HttpRequestError.Unknown, no cause", nameof(FailureKind.Network) },
        { "HttpRequestError.UserAuthenticationError, no cause", nameof(FailureKind.Network) },
        { "HttpRequestError.VersionNegotiationError, no cause", nameof(FailureKind.Network) },

        // Bare exceptions.
        { "SocketException ConnectionRefused", nameof(FailureKind.ConnectError) },
        { "SocketException HostNotFound", nameof(FailureKind.ConnectError) },
        { "SocketException ConnectionReset", nameof(FailureKind.ConnectionReset) },
        { "SocketException ConnectionAborted", nameof(FailureKind.ConnectionReset) },
        { "IOException", nameof(FailureKind.ConnectionReset) },
        { "HttpIOException InvalidResponse", nameof(FailureKind.RemoteProtocolError) },
        { "HttpIOException ResponseEnded", nameof(FailureKind.ConnectionReset) },
        { "AuthenticationException (TLS)", nameof(FailureKind.ConnectError) },
        { "DecoderFallbackException", nameof(FailureKind.DecodingError) },
        { "TradeSmartException", nameof(FailureKind.HookSdkError) },
        { "InvalidOperationException (write-once body re-sent)", nameof(FailureKind.HookException) },
        { "ObjectDisposedException", nameof(FailureKind.HookException) },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void EachRowOfTheTableMapsToItsKind(string row, string kind)
    {
        FailureKinds.Phase phase = row.Contains("(pool)", StringComparison.Ordinal)
            ? FailureKinds.Phase.Pool
            : FailureKinds.Phase.Sent;

        Assert.Equal(Enum.Parse<FailureKind>(kind), FailureKinds.Classify(Exception(row), phase));
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void ConnectAndSentClassifyAlike(string row, string kind)
    {
        Exception error = Exception(row);

        Assert.Equal(
            FailureKinds.Classify(error, FailureKinds.Phase.Sent),
            FailureKinds.Classify(error, FailureKinds.Phase.Connect));
        Assert.False(string.IsNullOrEmpty(kind));
    }

    public static TheoryData<string> VectorCases() =>
        [.. VectorFiles.Load("transport_failures.json").Cases.Select(c => c.Name)];

    /// <summary>
    /// Every case of <c>transport_failures.json</c>: the failure kind on that call becomes the expected error type. The
    /// request counts (a read's retries) belong to the client; <c>keyboard_interrupt</c> is the caller's
    /// cancellation, which the transport rethrows as <see cref="OperationCanceledException"/> (never an SDK error).
    /// </summary>
    [Theory]
    [MemberData(nameof(VectorCases))]
    public void EachVectorCaseGivesItsErrorType(string name)
    {
        VectorCase vector = VectorFiles.Load("transport_failures.json").Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        string call = (string)input["call"]!;
        string failure = (string)input["failure"]!;
        string error = (string)expected["error"]!;
        bool stateChanging = call != "limits";
        string endpoint = call switch
        {
            "place_order" => "PlaceOrder",
            "cancel_order" => "CancelOrder",
            "place_gtt" => "PlaceGTTOrder",
            "modify_gtt" => "ModifyGTTOrder",
            "cancel_gtt" => "CancelGTTOrder",
            "request_order_book_state_changing" => "OrderBook",
            "limits" => "Limits",
            _ => throw new InvalidDataException("unknown call " + call),
        };
        FailureKind kind = Assert.Single(Enum.GetValues<FailureKind>(), k => FailureKinds.Word(k) == failure);

        if (failure == "keyboard_interrupt")
        {
            Assert.Equal("KeyboardInterrupt", error);
            Assert.Equal(FailureKind.Cancelled, kind);
            Assert.Throws<ArgumentOutOfRangeException>(() => FailureKinds.ToException(kind, stateChanging, endpoint));
            return;
        }

        TradeSmartException result = failure == "hook_sdk_error"
            ? TransportFailure.Of(Server(endpoint), FailureKinds.Phase.Sent).ToException(stateChanging, endpoint)
            : FailureKinds.ToException(kind, stateChanging, endpoint);

        Assert.Equal(error.Replace("Error", "Exception", StringComparison.Ordinal), result.GetType().Name);
        if (result is OrderStatusUnknownException unknown)
        {
            Assert.Equal(endpoint, unknown.Endpoint);
            string hint = endpoint.Contains("GTT", StringComparison.Ordinal) ? "pending_gtts()" : "orders()";
            Assert.Contains("check " + hint + " before retrying", unknown.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AReadPassesTheSdkErrorRaisedWhileSendingThroughUnchanged()
    {
        ServerException own = Server("Limits");

        Assert.Same(own, TransportFailure.Of(own, FailureKinds.Phase.Sent).ToException(stateChanging: false, "Limits"));
    }

    [Fact]
    public void TheWriteOnceBodyRefusingASecondWriteEndsAsUnknownOnAWrite()
    {
        var wrapper = new HttpRequestException(
            HttpRequestError.Unknown,
            "An error occurred while sending the request.",
            new InvalidOperationException("request body already sent"));

        var failure = TransportFailure.Of(wrapper, FailureKinds.Phase.Sent, bodyTaken: true);
        TradeSmartException error = failure.ToException(stateChanging: true, Endpoint);

        OrderStatusUnknownException unknown = Assert.IsType<OrderStatusUnknownException>(error);
        Assert.True(failure.SendStarted);
        Assert.Equal(
            "PlaceOrder: order status unknown: InvalidOperationException during the request; check orders() before retrying",
            unknown.Message);
    }

    [Theory]
    [InlineData("ArgumentException")]
    [InlineData("FormatException")]
    [InlineData("NotSupportedException")]
    public void AnUnmappedExceptionOnAWriteAfterSendingIsUnknown(string typeName)
    {
        Exception error = typeName switch
        {
            "ArgumentException" => new ArgumentException("secret value 123"),
            "FormatException" => new FormatException("secret value 123"),
            _ => new NotSupportedException("secret value 123"),
        };

        var failure = TransportFailure.Of(error, FailureKinds.Phase.Sent);
        TradeSmartException write = failure.ToException(stateChanging: true, Endpoint);
        TradeSmartException read = failure.ToException(stateChanging: false, "Limits");

        Assert.IsType<OrderStatusUnknownException>(write);
        Assert.Contains(typeName + " during the request", write.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", write.Message, StringComparison.Ordinal);
        Assert.Equal("Limits: unexpected error (" + typeName + ")", Assert.IsType<NetworkException>(read).Message);
        Assert.Null(write.InnerException);
    }

    [Fact]
    public void AConnectKindAfterTheWriteOnceBodyWasTakenIsNeverDefinitive()
    {
        var refused = new HttpRequestException(
            HttpRequestError.ConnectionError,
            "Connection refused",
            new SocketException((int)SocketError.ConnectionRefused));

        var untouched = TransportFailure.Of(refused, FailureKinds.Phase.Sent, bodyTaken: false);
        var taken = TransportFailure.Of(refused, FailureKinds.Phase.Sent, bodyTaken: true);

        Assert.Equal(FailureKind.ConnectError, untouched.Kind);
        Assert.False(untouched.SendStarted);
        Assert.IsType<NetworkException>(untouched.ToException(stateChanging: true, Endpoint));
        Assert.Equal(FailureKind.Network, taken.Kind);
        Assert.True(taken.SendStarted);
        Assert.IsType<OrderStatusUnknownException>(taken.ToException(stateChanging: true, Endpoint));
    }

    [Theory]
    [InlineData(nameof(FailureKind.PoolTimeout), true, false)]
    [InlineData(nameof(FailureKind.ConnectError), false, false)]
    [InlineData(nameof(FailureKind.ConnectTimeout), false, false)]
    [InlineData(nameof(FailureKind.ReadTimeout), false, true)]
    [InlineData(nameof(FailureKind.ConnectionReset), false, true)]
    [InlineData(nameof(FailureKind.HookException), false, true)]
    public void SendStartedUnlessTheKindProvesNothingWasSent(string kindName, bool pool, bool started)
    {
        FailureKind kind = Enum.Parse<FailureKind>(kindName);
        FailureKinds.Phase phase = pool ? FailureKinds.Phase.Pool : FailureKinds.Phase.Sent;
        Exception error = kind switch
        {
            FailureKind.PoolTimeout or FailureKind.ReadTimeout => new TimeoutException(),
            FailureKind.ConnectError => new SocketException((int)SocketError.ConnectionRefused),
            FailureKind.ConnectTimeout => new TaskCanceledException("t", new TimeoutException()),
            FailureKind.ConnectionReset => new IOException("reset"),
            _ => new InvalidOperationException(),
        };

        var failure = TransportFailure.Of(error, phase);

        Assert.Equal(kind, failure.Kind);
        Assert.Equal(started, failure.SendStarted);
    }

    [Fact]
    public void ACancellationThatIsNotTheCallersIsATransportError()
    {
        // The transport rethrows the caller's own cancellation itself; one that reaches a TransportFailure came from
        // elsewhere (the client disposed during the call).
        var failure = TransportFailure.Of(new TaskCanceledException(), FailureKinds.Phase.Sent);

        Assert.Equal(FailureKind.Network, failure.Kind);
        Assert.IsType<OrderStatusUnknownException>(failure.ToException(stateChanging: true, Endpoint));
    }

    [Fact]
    public void TheMessagesNameTheEndpointAndNoValue()
    {
        Assert.Equal(
            "PlaceOrder: timed out waiting for a free connection; nothing was sent",
            FailureKinds.ToException(FailureKind.PoolTimeout, true, Endpoint).Message);
        Assert.Equal(
            "PlaceOrder: connect timed out",
            FailureKinds.ToException(FailureKind.ConnectTimeout, true, Endpoint).Message);
        Assert.Equal(
            "PlaceOrder: could not connect (SocketException)",
            FailureKinds.ToException(FailureKind.ConnectError, true, Endpoint, "SocketException").Message);
        Assert.Equal(
            "Limits: request timed out",
            FailureKinds.ToException(FailureKind.ReadTimeout, false, "Limits").Message);
        Assert.Equal(
            "Limits: network error (connection_reset)",
            FailureKinds.ToException(FailureKind.ConnectionReset, false, "Limits").Message);
        Assert.Equal(
            "CancelGTTOrder: order status unknown: read_timeout after the request may have been sent;"
                + " check pending_gtts() before retrying",
            FailureKinds.ToException(FailureKind.ReadTimeout, true, "CancelGTTOrder").Message);
    }

    [Theory]
    [InlineData(nameof(FailureKind.Cancelled))]
    [InlineData(nameof(FailureKind.Server))]
    [InlineData(nameof(FailureKind.RateLimit))]
    [InlineData(nameof(FailureKind.Api))]
    public void KindsThatAreNotTransportFailuresHaveNoTransportException(string kind) =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FailureKinds.ToException(Enum.Parse<FailureKind>(kind), true, Endpoint));

    [Fact]
    public void TheFailureNeverChainsOrQuotesTheUnderlyingException()
    {
        var error = new HttpRequestException(
            HttpRequestError.Unknown,
            "Bearer abc.def secret",
            new IOException("Authorization: Bearer abc.def"));

        var failure = TransportFailure.Of(error, FailureKinds.Phase.Sent);

        Assert.Null(failure.InnerException);
        Assert.DoesNotContain("abc", failure.Message, StringComparison.Ordinal);
        Assert.Equal("IOException", failure.TypeName);
    }

    private static ServerException Server(string endpoint) =>
        new("server error", endpoint, 500, null, null, null);

    private static Exception Exception(string row) => row switch
    {
        "permit wait TimeoutException (pool)" or "read deadline TimeoutException" => new TimeoutException(),
        "connect timeout: OperationCanceledException <- TimeoutException" =>
            new TaskCanceledException("The operation was canceled.", new TimeoutException("ConnectTimeout")),
        "caller's cancellation: TaskCanceledException" => new TaskCanceledException(),
        "caller's cancellation: OperationCanceledException <- IOException" =>
            new OperationCanceledException("canceled", new IOException("aborted")),
        "HttpRequestError.NameResolutionError" =>
            new HttpRequestException(HttpRequestError.NameResolutionError, "m", new SocketException((int)SocketError.HostNotFound)),
        "HttpRequestError.ConnectionError <- SocketException refused" =>
            new HttpRequestException(HttpRequestError.ConnectionError, "m", new SocketException((int)SocketError.ConnectionRefused)),
        "HttpRequestError.SecureConnectionError <- AuthenticationException" =>
            new HttpRequestException(HttpRequestError.SecureConnectionError, "m", new TlsAuthenticationException("tls")),
        "HttpRequestError.ProxyTunnelError" => new HttpRequestException(HttpRequestError.ProxyTunnelError, "m"),
        "HttpRequestError.InvalidResponse" => new HttpRequestException(HttpRequestError.InvalidResponse, "m"),
        "HttpRequestError.HttpProtocolError" => new HttpRequestException(HttpRequestError.HttpProtocolError, "m"),
        "HttpRequestError.ConfigurationLimitExceeded" =>
            new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded, "m"),
        "HttpRequestError.ResponseEnded <- HttpIOException" =>
            new HttpRequestException(HttpRequestError.ResponseEnded, "m", new HttpIOException(HttpRequestError.ResponseEnded)),
        "HttpRequestError.Unknown <- IOException <- SocketException reset" =>
            new HttpRequestException(
                HttpRequestError.Unknown,
                "m",
                new IOException("reset", new SocketException((int)SocketError.ConnectionReset))),
        "HttpRequestError.Unknown <- HttpIOException InvalidResponse" =>
            new HttpRequestException(HttpRequestError.Unknown, "m", new HttpIOException(HttpRequestError.InvalidResponse)),
        "HttpRequestError.Unknown <- HttpIOException ResponseEnded" =>
            new HttpRequestException(HttpRequestError.Unknown, "m", new HttpIOException(HttpRequestError.ResponseEnded)),
        "HttpRequestError.Unknown <- SocketException refused" =>
            new HttpRequestException(HttpRequestError.Unknown, "m", new SocketException((int)SocketError.ConnectionRefused)),
        "HttpRequestError.Unknown <- AuthenticationException" =>
            new HttpRequestException(HttpRequestError.Unknown, "m", new TlsAuthenticationException("renegotiation")),
        "HttpRequestError.Unknown <- DecoderFallbackException" =>
            new HttpRequestException(HttpRequestError.Unknown, "m", new DecoderFallbackException("bad byte")),
        "HttpRequestError.Unknown <- InvalidOperationException (write-once body re-sent)" =>
            new HttpRequestException(HttpRequestError.Unknown, "m", new InvalidOperationException("request body already sent")),
        "HttpRequestError.Unknown, no cause" => new HttpRequestException(HttpRequestError.Unknown, "m"),
        "HttpRequestError.UserAuthenticationError, no cause" =>
            new HttpRequestException(HttpRequestError.UserAuthenticationError, "m"),
        "HttpRequestError.VersionNegotiationError, no cause" =>
            new HttpRequestException(HttpRequestError.VersionNegotiationError, "m"),
        "SocketException ConnectionRefused" => new SocketException((int)SocketError.ConnectionRefused),
        "SocketException HostNotFound" => new SocketException((int)SocketError.HostNotFound),
        "SocketException ConnectionReset" => new SocketException((int)SocketError.ConnectionReset),
        "SocketException ConnectionAborted" => new SocketException((int)SocketError.ConnectionAborted),
        "IOException" => new IOException("Unable to read data from the transport connection"),
        "HttpIOException InvalidResponse" => new HttpIOException(HttpRequestError.InvalidResponse),
        "HttpIOException ResponseEnded" => new HttpIOException(HttpRequestError.ResponseEnded),
        "AuthenticationException (TLS)" => new TlsAuthenticationException("handshake failed"),
        "DecoderFallbackException" => new DecoderFallbackException("bad byte"),
        "TradeSmartException" => Server(Endpoint),
        "InvalidOperationException (write-once body re-sent)" => new InvalidOperationException("request body already sent"),
        "ObjectDisposedException" => new ObjectDisposedException("HttpClient"),
        _ => throw new ArgumentException("unknown row " + row, nameof(row)),
    };
}
