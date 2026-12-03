using System.Net;
using System.Net.Http.Headers;
using System.Text;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>
/// Proves that a state-changing POST reaches the server at most once, even when the HTTP handler would
/// transparently re-send a request whose pooled connection failed before any response byte arrived.
/// Each scenario first runs a baseline with a re-sendable <see cref="ByteArrayContent"/> through the
/// shared handler and writes what the server received to the test output (the finding, not asserted),
/// then asserts the outcome with <see cref="WriteOnceContent"/> through the handler the SDK uses for
/// state-changing calls (<see cref="HandlerFactory.WriteMode"/>).
/// </summary>
public sealed class HiddenResendTests
{
    private const string First = "/Post1";
    private const string Second = "/Post2";

    private static readonly ClientConfig Settings = ClientConfig.Default;

    public enum Form
    {
        Send,
        SendAsync,
    }

    private enum Body
    {
        Baseline,
        WriteOnce,
        None,
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task ResetAfterBodyOnReusedConnection(Form form)
    {
        static ServerAction Script(ReceivedRequest request) =>
            request.GlobalIndex == 2 ? ServerAction.ResetAfterBody : ServerAction.Answer;

        Outcome baseline = await RunAsync(form, Body.Baseline, Script, idleClose: null, pause: TimeSpan.Zero);
        Report(nameof(ResetAfterBodyOnReusedConnection), form, baseline);

        Outcome outcome = await RunAsync(form, Body.WriteOnce, Script, idleClose: null, pause: TimeSpan.Zero);
        Report(nameof(ResetAfterBodyOnReusedConnection), form, outcome);
        AssertScenarioRan(outcome, reused: HandlerFactory.WriteMode == WriteMode.Pooled);
        Assert.True(outcome.SecondCount <= 1, $"POST 2 reached the server {outcome.SecondCount} times");
        Assert.NotNull(outcome.Error);
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task IdleCloseRaceOnReusedConnection(Form form)
    {
        static ServerAction Script(ReceivedRequest request) =>
            request.GlobalIndex == 2
                ? ServerAction.CloseAfterRequestLine
                : ServerAction.Answer;

        Outcome baseline = await RunAsync(form, Body.Baseline, Script, idleClose: null, pause: TimeSpan.Zero);
        Report(nameof(IdleCloseRaceOnReusedConnection), form, baseline);

        Outcome outcome = await RunAsync(form, Body.WriteOnce, Script, idleClose: null, pause: TimeSpan.Zero);
        Report(nameof(IdleCloseRaceOnReusedConnection), form, outcome);
        AssertScenarioRan(outcome, reused: HandlerFactory.WriteMode == WriteMode.Pooled);
        Assert.True(outcome.SecondCount <= 1, $"POST 2 reached the server {outcome.SecondCount} times");
        Assert.NotNull(outcome.Error);
    }

    /// <summary>
    /// Control: the idle-close race does reach the handler's own re-send path. A POST without a body
    /// (which the SDK never sends for a write) is re-sent on a new connection, and the server counts it
    /// twice; so the counts of the scenarios above would show a re-send of a POST with a body too.
    /// </summary>
    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task IdleCloseRaceResendsAPostWithoutABody(Form form)
    {
        static ServerAction Script(ReceivedRequest request) =>
            request.GlobalIndex == 2 ? ServerAction.CloseAfterRequestLine : ServerAction.Answer;

        Outcome outcome = await RunAsync(form, Body.None, Script, idleClose: null, pause: TimeSpan.Zero);
        Report(nameof(IdleCloseRaceResendsAPostWithoutABody), form, outcome);

        Assert.Null(outcome.Error);
        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(
            [(1, 2), (2, 1)],
            outcome.Requests.Where(request => request.Path == Second)
                .Select(request => (request.ConnectionId, request.IndexOnConnection)));
    }

    [Theory]
    [InlineData(Form.Send)]
    [InlineData(Form.SendAsync)]
    public async Task IdleCloseAfterExpiry(Form form)
    {
        static ServerAction Script(ReceivedRequest request) => ServerAction.Answer;
        var idleClose = TimeSpan.FromSeconds(1);
        var pause = TimeSpan.FromSeconds(3);

        Outcome baseline = await RunAsync(form, Body.Baseline, Script, idleClose, pause);
        Report(nameof(IdleCloseAfterExpiry), form, baseline);

        Outcome outcome = await RunAsync(form, Body.WriteOnce, Script, idleClose, pause);
        Report(nameof(IdleCloseAfterExpiry), form, outcome);
        Assert.Null(outcome.Error);
        Assert.Equal(HttpStatusCode.OK, outcome.Status);
        Assert.Equal(1, outcome.SecondCount);
        Assert.Equal(2, outcome.Connections);
        Assert.Equal(2, outcome.Requests.Single(request => request.Path == Second).ConnectionId);
    }

    /// <summary>POST 1 must have gone out and been answered; with pooling, POST 2 first went out on its connection.</summary>
    private static void AssertScenarioRan(Outcome outcome, bool reused)
    {
        ReceivedRequest first = Assert.Single(outcome.Requests, request => request.Path == First);
        Assert.Equal("jData={\"n\":1}", first.Body);
        ReceivedRequest second = outcome.Requests.First(request => request.Path == Second);
        Assert.Equal(reused ? first.ConnectionId : first.ConnectionId + 1, second.ConnectionId);
    }

    private static async Task<Outcome> RunAsync(
        Form form,
        Body body,
        Func<ReceivedRequest, ServerAction> script,
        TimeSpan? idleClose,
        TimeSpan pause)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var server = new LoopbackHttpServer(script, idleClose);
        SocketsHttpHandler handler = body == Body.WriteOnce && HandlerFactory.WriteMode == WriteMode.FreshConnection
            ? HandlerFactory.CreateFresh(Settings)
            : HandlerFactory.CreateShared(Settings);
        Exception? error = null;
        HttpStatusCode? status = null;
        using (var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) })
        {
            HttpStatusCode firstStatus = await PostAsync(client, form, body, server.UriFor(First), 1, cancellationToken);
            Assert.Equal(HttpStatusCode.OK, firstStatus);
            if (pause > TimeSpan.Zero)
            {
                await Task.Delay(pause, cancellationToken);
            }

            try
            {
                status = await PostAsync(client, form, body, server.UriFor(Second), 2, cancellationToken);
            }
            catch (Exception caught) when (caught is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                error = caught;
            }
        }

        await server.StopAsync();
        return new Outcome(body, server.Requests, server.ConnectionCount, status, error);
    }

    private static async Task<HttpStatusCode> PostAsync(
        HttpClient client,
        Form form,
        Body body,
        Uri uri,
        int number,
        CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("jData={\"n\":" + number + "}");
        HttpContent? content = body switch
        {
            Body.WriteOnce => new WriteOnceContent(bytes),
            Body.Baseline => new ByteArrayContent(bytes),
            _ => null,
        };
        content?.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = content,
        };
        if (form == Form.Send)
        {
            using HttpResponseMessage response = client.Send(request, cancellationToken);
            using var reader = new StreamReader(response.Content.ReadAsStream(cancellationToken));
            Assert.Equal("{\"stat\":\"Ok\"}", reader.ReadToEnd());
            return response.StatusCode;
        }
        else
        {
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            Assert.Equal("{\"stat\":\"Ok\"}", await response.Content.ReadAsStringAsync(cancellationToken));
            return response.StatusCode;
        }
    }

    private static void Report(string scenario, Form form, Outcome outcome)
    {
        string connections = string.Join(
            ", ",
            outcome.Requests.Where(request => request.Path == Second)
                .Select(request => $"conn {request.ConnectionId} #{request.IndexOnConnection}"
                    + (request.Body is null ? " (body not read)" : $" (body {request.Body.Length} B)")));
        string result = outcome.Error is null
            ? $"success {(int?)outcome.Status}"
            : $"{outcome.Error.GetType().Name}: {Describe(outcome.Error)}";
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[hidden-resend] {scenario} {form} {outcome.Body}: POST 2 received {outcome.SecondCount}x"
            + $" [{connections}], connections {outcome.Connections}, client saw {result},"
            + $" runtime {Environment.Version}, write mode {HandlerFactory.WriteMode}");
    }

    private static string Describe(Exception error)
    {
        var parts = new List<string>();
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            parts.Add($"{current.GetType().Name}({current.Message})");
        }

        return string.Join(" <- ", parts);
    }

    private sealed record Outcome(
        Body Body,
        IReadOnlyList<ReceivedRequest> Requests,
        int Connections,
        HttpStatusCode? Status,
        Exception? Error)
    {
        public int SecondCount => Requests.Count(request => request.Path == Second);
    }
}
