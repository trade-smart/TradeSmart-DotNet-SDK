using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Logging;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Instruments;

/// <summary>
/// The script master of one client (contract §8; Python <c>instruments.py</c>): the download with the
/// freshness rules of §8.2, the unzip, the atomic save, the parse and the parsed-row cache of §8.4. Thread-safe; the
/// blocking and the async form share every step except how they wait.
/// </summary>
/// <remarks>
/// <para>
/// The download is a <c>GET {script_master_base_url}/{EXCH}_symbols.txt.zip</c> with the <c>User-Agent</c> (and
/// <c>If-Modified-Since</c> for a re-check), no <c>Authorization</c>, no rate limit, never retried and never redirected
/// (a 3xx is a <see cref="ResponseParseException"/>). It waits at most <c>read_timeout</c> for the headers and then for
/// each part of the body (the zip of a large exchange on a slow link may take longer in all). Each download goes through
/// a transport of its own from the factory, disposed afterwards: <see cref="HandlerTransport.ForSingleDownload"/> (a new
/// connection) in production, the client's test transport in tests.
/// </para>
/// <para>
/// One download per file at a time: callers that find the same file stale (threads, a client and a stream) wait for one
/// download (<see cref="Downloads"/>, process-wide, by target path), then decide again and find the file it saved or
/// re-checked fresh. Each save is atomic, so the file is always whole.
/// </para>
/// </remarks>
internal sealed class ScriptMaster
{
    /// <summary>The endpoint name script-master errors carry.</summary>
    public const string Endpoint = "script_master";

    /// <summary>Error bodies are cut to this many characters, after redaction (contract §8.1, §13).</summary>
    private const int ErrorBodyLimit = 500;

    private readonly ClientConfig _config;
    private readonly Func<ITransport> _transports;
    private readonly TimeProvider _time;
    private readonly SdkLog _log;
    private readonly IEnvironment _environment;
    private readonly Func<bool> _isClosed;
    private readonly RowCache _rowCache = new();

    /// <summary>
    /// One gate per target file (its full path, compared ignoring case on Windows as its file system does), shared by
    /// every client and stream of the process.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Downloads =
        new(PathComparer(OperatingSystem.IsWindows()));

    /// <summary>The script master of a client.</summary>
    /// <param name="config">The validated configuration.</param>
    /// <param name="transports">A transport for one download each; every one is disposed after its download.</param>
    /// <param name="time">The clock (freshness, the sidecar stamp).</param>
    /// <param name="log">The SDK's loggers (<c>tradesmart.instruments</c>).</param>
    /// <param name="environment">The environment (the cache folder, <c>~</c>, the current folder).</param>
    /// <param name="isClosed">Whether the client is closed.</param>
    public ScriptMaster(
        ClientConfig config,
        Func<ITransport> transports,
        TimeProvider time,
        SdkLog log,
        IEnvironment environment,
        Func<bool> isClosed)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(transports);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(isClosed);
        _config = config;
        _transports = transports;
        _time = time;
        _log = log;
        _environment = environment;
        _isClosed = isClosed;
    }

    /// <summary>The transports of a client: its test transport (never disposed by a download), else a fresh single-download one.</summary>
    /// <param name="wired">The client's test transport, or <see langword="null"/>.</param>
    /// <param name="config">The configuration.</param>
    /// <returns>A factory of one transport per download.</returns>
    public static Func<ITransport> Transports(ITransport? wired, ClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return wired is null ? () => HandlerTransport.ForSingleDownload(config) : () => new Unowned(wired);
    }

    /// <summary>The upper-case code of a known exchange (contract §2.3).</summary>
    /// <param name="exchange">The exchange.</param>
    /// <returns>Its wire code, such as <c>NSE</c>.</returns>
    /// <exception cref="ArgumentException">The exchange is not one of <see cref="Exchange"/>'s members (Python's <c>ValueError</c>).</exception>
    public static string ExchangeCode(Exchange exchange) =>
        exchange.IsKnown
            ? exchange.Wire
            : throw new ArgumentException(
                "unknown exchange '" + exchange.Wire + "'; allowed: NSE, BSE, NFO, BFO, CDS, BCD, MCX", nameof(exchange));

    /// <summary>A script-master <see cref="ResponseParseException"/>: HTTP status 200, empty body.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The exception.</returns>
    public static ResponseParseException ParseError(string message) => new(message, Endpoint, 200, "");

    // ---- the client methods ---------------------------------------------------------------------------

    /// <summary><c>DownloadInstruments</c> (§8.1, §8.2): saves <c>&lt;EXCH&gt;_symbols.txt</c> unless it is fresh.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="destDir">The folder, or <see langword="null"/> for <c>instruments_dir</c>, else the cache folder.</param>
    /// <param name="force">Whether to download even a fresh file.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The file's full path.</returns>
    public string Download(Exchange exchange, string? destDir, bool force, CancellationToken cancellationToken)
    {
        (string code, string target, FreshnessDecision decision, DateTimeOffset now) = Plan(exchange, destDir, force);
        if (decision.Action == FreshnessAction.UseCached)
        {
            return target;
        }

        SemaphoreSlim gate = Gate(target);
        gate.Wait(cancellationToken);
        try
        {
            // Decided again: a download that ran while this call waited may have made the file fresh.
            (code, target, decision, now) = Plan(exchange, destDir, force);
            if (decision.Action == FreshnessAction.UseCached)
            {
                return target;
            }

            return Fetch(code, target, decision.IfModifiedSince, now, cancellationToken)
                ?? Fetch(code, target, null, now, cancellationToken)
                ?? throw new InvalidOperationException("a full download never re-checks");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The async form of <see cref="Download"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="destDir">The folder, or <see langword="null"/>.</param>
    /// <param name="force">Whether to download even a fresh file.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The file's full path.</returns>
    public async Task<string> DownloadAsync(Exchange exchange, string? destDir, bool force, CancellationToken cancellationToken)
    {
        (string code, string target, FreshnessDecision decision, DateTimeOffset now) = Plan(exchange, destDir, force);
        if (decision.Action == FreshnessAction.UseCached)
        {
            return target;
        }

        SemaphoreSlim gate = Gate(target);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (code, target, decision, now) = Plan(exchange, destDir, force);
            if (decision.Action == FreshnessAction.UseCached)
            {
                return target;
            }

            return await FetchAsync(code, target, decision.IfModifiedSince, now, cancellationToken).ConfigureAwait(false)
                ?? await FetchAsync(code, target, null, now, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("a full download never re-checks");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// <c>Instruments</c>: the rows, downloaded at most once per daily refresh and parsed once per file version (the
    /// parsed-row cache of <see cref="Index"/>): the same read-only list until the file changes.
    /// </summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The rows (read-only).</returns>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> Instruments(Exchange exchange, CancellationToken cancellationToken) =>
        Index(exchange, cancellationToken).Rows;

    /// <summary>The async form of <see cref="Instruments"/>; a parse runs on the thread pool.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The rows (read-only).</returns>
    public Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> InstrumentsAsync(
        Exchange exchange, CancellationToken cancellationToken) =>
        RowsAsync(exchange, cancellationToken);

    /// <summary>
    /// The §8.4 indexes of the exchange's script master (downloaded or reused per §8.2, parsed once per file version):
    /// where <c>PlaceSlicedOrder</c>, <c>OptionGreeks</c> and the live option chain look contracts up.
    /// </summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The index; the same object until the file changes.</returns>
    public RowCache.Index Index(Exchange exchange, CancellationToken cancellationToken)
    {
        string code = ExchangeCode(exchange);
        return WithFile(exchange, file => _rowCache.Get(code, file), cancellationToken);
    }

    /// <summary>The async form of <see cref="Index"/>; a parse runs on the thread pool.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The index.</returns>
    public async Task<RowCache.Index> IndexAsync(Exchange exchange, CancellationToken cancellationToken)
    {
        string code = ExchangeCode(exchange);
        return await WithFileAsync(exchange, file => _rowCache.Get(code, file), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads (or reuses) the exchange's file and reads it. A file removed between the download and the read (a
    /// cleanup job, another process) is downloaded once more; removed again, <see cref="ResponseParseException"/> (§8.2).
    /// </summary>
    /// <typeparam name="T">What is read.</typeparam>
    /// <param name="exchange">The exchange.</param>
    /// <param name="read">Reads the file; <see cref="FileNotFoundException"/> or <see cref="DirectoryNotFoundException"/> when it is gone.</param>
    /// <param name="cancellationToken">Cancels the downloads.</param>
    /// <returns>What <paramref name="read"/> returned.</returns>
    public T WithFile<T>(Exchange exchange, Func<string, T> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        string file = Download(exchange, null, false, cancellationToken);
        try
        {
            return read(file);
        }
        catch (Exception error) when (IsMissing(error))
        {
            file = Download(exchange, null, false, cancellationToken);
        }

        try
        {
            return read(file);
        }
        catch (Exception error) when (IsMissing(error))
        {
            throw Vanished(file);
        }
    }

    /// <summary>The async form of <see cref="WithFile{T}"/>: <paramref name="read"/> runs on the thread pool.</summary>
    /// <typeparam name="T">What is read.</typeparam>
    /// <param name="exchange">The exchange.</param>
    /// <param name="read">Reads the file.</param>
    /// <param name="cancellationToken">Cancels the downloads.</param>
    /// <returns>What <paramref name="read"/> returned.</returns>
    public async Task<T> WithFileAsync<T>(Exchange exchange, Func<string, T> read, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        string file = await DownloadAsync(exchange, null, false, cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => read(file), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsMissing(error))
        {
            file = await DownloadAsync(exchange, null, false, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await Task.Run(() => read(file), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (IsMissing(error))
        {
            throw Vanished(file);
        }
    }

    private async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> RowsAsync(
        Exchange exchange, CancellationToken cancellationToken) =>
        (await IndexAsync(exchange, cancellationToken).ConfigureAwait(false)).Rows;

    /// <summary>How the download gates compare target paths.</summary>
    /// <param name="windows">Whether the paths are Windows paths.</param>
    /// <returns>The comparer.</returns>
    internal static StringComparer PathComparer(bool windows) =>
        windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The download gate of <paramref name="target"/>.</summary>
    private static SemaphoreSlim Gate(string target) =>
        Downloads.GetOrAdd(Path.GetFullPath(target), static _ => new SemaphoreSlim(1, 1));

    // ---- one request ----------------------------------------------------------------------------------

    private static bool IsMissing(Exception error) => error is FileNotFoundException or DirectoryNotFoundException;

    private static ResponseParseException Vanished(string file) => ParseError(
        "script master file " + Path.GetFileName(file)
        + " was removed before it could be read; download the instruments again");

    private static string TrimSlashes(string text) => text.TrimEnd('/');

    private static ApiException StatusError(RawResponse response)
    {
        int status = response.Status;
        string message = Endpoint + ": HTTP " + status.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string raw = Redactor.Redact(response.BodyText, ErrorBodyLimit);
        return status switch
        {
            401 or 403 => new AuthenticationException(message, Endpoint, status, null, null, raw),
            404 => new NotFoundException(message, Endpoint, status, null, null, raw),
            429 => new RateLimitException(message, Endpoint, status, null, null, raw, null),
            >= 500 => new ServerException(message, Endpoint, status, null, null, raw),
            _ => new ApiException(message, Endpoint, status, null, null, raw),
        };
    }

    /// <summary>The checks and the decision before any request: closed, the exchange, the target, freshness.</summary>
    private (string Code, string Target, FreshnessDecision Decision, DateTimeOffset Now) Plan(
        Exchange exchange, string? destDir, bool force)
    {
        EnsureOpen();
        string code = ExchangeCode(exchange); // checked before any path is built
        string target = CacheFolder.Target(code, destDir, _config, _environment);
        DateTimeOffset now = _time.GetUtcNow();
        return (code, target, Freshness.Decide(target, force, _config, now), now);
    }

    private void EnsureOpen()
    {
        if (_isClosed())
        {
            throw new ConfigurationException(Calls.CallEngine.ClosedMessage);
        }
    }

    private PreparedRequest Request(string code, string? ifModifiedSince)
    {
        var uri = new Uri(TrimSlashes(_config.ScriptMasterBaseUrl) + "/" + code + "_symbols.txt.zip", UriKind.Absolute);
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ifModifiedSince is not null)
        {
            headers["If-Modified-Since"] = ifModifiedSince;
        }

        return new PreparedRequest(uri, headers, null);
    }

    /// <summary>One GET, conditional when <paramref name="ifModifiedSince"/> is set; <see langword="null"/> when a 304 found the file gone.</summary>
    private string? Fetch(string code, string target, string? ifModifiedSince, DateTimeOffset now, CancellationToken cancellationToken)
    {
        RawResponse response;
        try
        {
            using ITransport transport = _transports();
            response = transport.Send(Request(code, ifModifiedSince), Options(), cancellationToken);
        }
        catch (TransportFailure failure)
        {
            return Failed(failure, target, ifModifiedSince is not null, now);
        }

        return Finish(response, code, target, ifModifiedSince is not null, now);
    }

    private async Task<string?> FetchAsync(
        string code, string target, string? ifModifiedSince, DateTimeOffset now, CancellationToken cancellationToken)
    {
        RawResponse response;
        try
        {
            using ITransport transport = _transports();
            response = await transport.SendAsync(Request(code, ifModifiedSince), Options(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TransportFailure failure)
        {
            return Failed(failure, target, ifModifiedSince is not null, now);
        }

        return Finish(response, code, target, ifModifiedSince is not null, now);
    }

    private static SendOptions Options() => new(StateChanging: false, OnSent: static () => { }, IdleBodyTimeout: true);

    /// <summary>A transport failure: a failed re-check keeps the saved file (network errors and timeouts), else it is thrown.</summary>
    private string Failed(TransportFailure failure, string target, bool conditional, DateTimeOffset now)
    {
        TradeSmartException error = failure.ToException(stateChanging: false, Endpoint);
        if ((error is NetworkException or RequestTimeoutException) && KeepCached(target, conditional, error, now))
        {
            return target;
        }

        throw error;
    }

    /// <summary>The downloaded (or still current) file; <see langword="null"/> after a 304 for a file deleted meanwhile.</summary>
    private string? Finish(RawResponse response, string code, string target, bool conditional, DateTimeOffset now)
    {
        int status = response.Status;
        if (conditional && status == 304)
        {
            if (!Freshness.IsFile(target))
            {
                _log.Write(
                    LogCategory.Instruments,
                    LogLevel.Debug,
                    "cached " + Path.GetFileName(target) + " vanished during the re-check; downloading it");
                return null;
            }

            Freshness.MarkChecked(target, now, _log); // not modified: the file is left untouched
            return target;
        }

        if (status >= 500)
        {
            ApiException error = StatusError(response);
            return KeepCached(target, conditional, error, now) ? target : throw error;
        }

        if (status >= 400)
        {
            throw StatusError(response);
        }

        if (status != 200)
        {
            // A 304 answers only a conditional request; to a full download it is just not a zip, not a redirect.
            string message = status is >= 300 and < 400 and not 304
                ? "script master download was redirected (HTTP " + status.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "); redirects are never followed"
                : "script master download returned HTTP " + status.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ", not a zip file";
            throw new ResponseParseException(message, Endpoint, status, "");
        }

        // Unzipped straight into the temp file (capped); the temp file goes on any failure.
        Freshness.WriteAtomic(target, stream => Unzip.ExtractTextMember(response.BodyBytes, code, stream));
        StampLastModified(target, response, now);
        Freshness.MarkChecked(target, now, _log);
        return target;
    }

    /// <summary>
    /// A failed re-check (network, timeout, 5xx) of a saved file keeps that file: one WARNING, and the check is recorded,
    /// so during an outage the server is asked at most once per re-check window. A first or forced download still fails,
    /// and so does any failure once the file has gone.
    /// </summary>
    private bool KeepCached(string target, bool conditional, TradeSmartException error, DateTimeOffset now)
    {
        if (!conditional || !Freshness.IsFile(target))
        {
            return false;
        }

        _log.Write(
            LogCategory.Instruments,
            LogLevel.Warning,
            "using the cached script master; re-check failed: " + error.GetType().Name);
        Freshness.MarkChecked(target, now, _log);
        return true;
    }

    /// <summary>
    /// Stamps the file with the server's <c>Last-Modified</c>, never later than now (a future-dated header cannot make a
    /// stale file look fresh). Without a usable header, or when the stamp cannot be set, the write time stays.
    /// </summary>
    private void StampLastModified(string target, RawResponse response, DateTimeOffset now)
    {
        IReadOnlyList<string> values = response.Header("Last-Modified");
        if (Freshness.ParseHttpDate(values.Count > 0 ? values[0] : null) is not { } modified)
        {
            return;
        }

        try
        {
            File.SetLastWriteTimeUtc(target, (modified > now ? now : modified).UtcDateTime);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log.Write(
                LogCategory.Instruments,
                LogLevel.Debug,
                "Could not set the modification time of " + Path.GetFileName(target) + "; keeping the write time");
        }
    }

    /// <summary>A transport that belongs to someone else: disposing it does nothing.</summary>
    private sealed class Unowned(ITransport inner) : ITransport
    {
        public RawResponse Send(PreparedRequest request, SendOptions options, CancellationToken cancellationToken) =>
            inner.Send(request, options, cancellationToken);

        public Task<RawResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken cancellationToken) =>
            inner.SendAsync(request, options, cancellationToken);

        public void Dispose()
        {
            // Not this download's to close.
        }
    }
}
