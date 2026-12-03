using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Params;

namespace TradeSmartOnline.Sdk;

/// <content>
/// The script master (contract §8): every instrument of an exchange, from the file TradeSmart publishes as
/// <c>{script_master_base_url}/{EXCH}_symbols.txt.zip</c>. The file is saved as <c>&lt;EXCH&gt;_symbols.txt</c> and
/// reused while it is fresh: written after the last daily refresh (<see cref="ClientConfig.ScriptMasterRefreshTime"/>,
/// 07:00 IST), or, for an older file, checked with the server (a conditional request) less than
/// <see cref="ClientConfig.ScriptMasterRecheckMinutes"/> ago. The download sends no token, is never retried and never
/// follows a redirect; a failed re-check of a saved file keeps that file (one WARNING on <c>tradesmart.instruments</c>).
/// </content>
public sealed partial class TradeSmart
{
    /// <summary>The client's script master (the download, the freshness rules and the parsed-row cache).</summary>
    internal Core.Instruments.ScriptMaster ScriptMaster { get; }

    /// <summary>
    /// Every instrument of <paramref name="exchange"/>: the script master's rows, keyed by its header cells (trimmed; the
    /// files end with an empty column, key <c>""</c>), every value a trimmed string. The file is downloaded at most once
    /// per daily refresh (callers that find it stale at the same time share one download) and parsed once per file
    /// version: later calls return the same read-only list until the file changes.
    /// </summary>
    /// <param name="exchange">The exchange; text converts in any case (<c>"nse"</c>).</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The rows in file order (read-only lists and dictionaries).</returns>
    /// <exception cref="ArgumentException">The exchange is not one of <see cref="Exchange"/>'s members; nothing is sent.</exception>
    /// <exception cref="ConfigurationException">The client is closed, or the home folder is needed and unknown.</exception>
    /// <exception cref="ResponseParseException">
    /// The download was redirected or is not a zip with a <c>.txt</c> file, the file is not UTF-8 text or not valid
    /// CSV, or it was removed twice before it could be read.
    /// </exception>
    /// <exception cref="ApiException">The server refused the download (<see cref="AuthenticationException"/>,
    /// <see cref="NotFoundException"/>, <see cref="RateLimitException"/>, <see cref="ServerException"/>).</exception>
    /// <exception cref="NetworkException">The download failed (also <see cref="RequestTimeoutException"/>).</exception>
    /// <exception cref="IOException">The file cannot be saved or read.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or the file may not be written or read (permissions).</exception>
    public IReadOnlyList<IReadOnlyDictionary<string, string>> Instruments(
        Exchange exchange, CancellationToken cancellationToken = default) =>
        ScriptMaster.Instruments(exchange, cancellationToken);

    /// <summary>The async form of <see cref="Instruments"/>; a parse runs on the thread pool.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The rows in file order (read-only).</returns>
    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> InstrumentsAsync(
        Exchange exchange, CancellationToken cancellationToken = default) =>
        await ScriptMaster.InstrumentsAsync(exchange, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Saves the script master of <paramref name="exchange"/> as <c>&lt;EXCH&gt;_symbols.txt</c> (atomically, stamped
    /// with the server's <c>Last-Modified</c> time) unless the saved file is still fresh, and returns its path. Without
    /// <see cref="DownloadInstrumentsParams.DestDir"/> the file goes to <see cref="ClientConfig.InstrumentsDir"/>, else
    /// to the user cache folder shared with the other TradeSmart SDKs.
    /// </summary>
    /// <param name="exchange">The exchange; text converts in any case (<c>"nse"</c>).</param>
    /// <param name="parameters">The folder and <c>Force</c>; <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The file's full path.</returns>
    /// <exception cref="ArgumentException">The exchange is not one of <see cref="Exchange"/>'s members; nothing is sent.</exception>
    /// <exception cref="ConfigurationException">The client is closed, or the home folder is needed and unknown.</exception>
    /// <exception cref="ResponseParseException">The download was redirected, or is not a zip with a <c>.txt</c> file.</exception>
    /// <exception cref="ApiException">The server refused the download (see <see cref="Instruments"/>).</exception>
    /// <exception cref="NetworkException">The download failed (also <see cref="RequestTimeoutException"/>).</exception>
    /// <exception cref="IOException">The file cannot be saved.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or the file may not be written (permissions).</exception>
    public string DownloadInstruments(
        Exchange exchange, DownloadInstrumentsParams? parameters = null, CancellationToken cancellationToken = default) =>
        ScriptMaster.Download(exchange, parameters?.DestDir, parameters?.Force ?? false, cancellationToken);

    /// <summary>The async form of <see cref="DownloadInstruments"/>.</summary>
    /// <param name="exchange">The exchange.</param>
    /// <param name="parameters">The folder and <c>Force</c>; <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The file's full path.</returns>
    public async Task<string> DownloadInstrumentsAsync(
        Exchange exchange, DownloadInstrumentsParams? parameters = null, CancellationToken cancellationToken = default) =>
        await ScriptMaster
            .DownloadAsync(exchange, parameters?.DestDir, parameters?.Force ?? false, cancellationToken)
            .ConfigureAwait(false);
}
