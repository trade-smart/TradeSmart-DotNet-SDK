namespace TradeSmartOnline.Sdk.Params;

/// <summary>The options of <c>TradeSmart.DownloadInstruments</c> (contract §2.3, §8). Immutable and reusable.</summary>
public sealed record DownloadInstrumentsParams
{
    /// <summary>
    /// The folder to save <c>&lt;EXCH&gt;_symbols.txt</c> in; <see langword="null"/> (the default) for
    /// <see cref="ClientConfig.InstrumentsDir"/>, else the user cache folder (<c>%LOCALAPPDATA%\tradesmart\Cache</c> on
    /// Windows, <c>$XDG_CACHE_HOME/tradesmart</c> or <c>~/.cache/tradesmart</c> elsewhere, shared with the other TradeSmart
    /// SDKs). A leading <c>~</c> is the home folder; a relative folder is relative to the current folder. The folder is
    /// created when needed.
    /// </summary>
    public string? DestDir { get; init; }

    /// <summary>
    /// Whether to download the file even when the saved one is still fresh (written after the last daily refresh, or
    /// checked with the server less than <see cref="ClientConfig.ScriptMasterRecheckMinutes"/> ago).
    /// <see langword="false"/> by default.
    /// </summary>
    public bool Force { get; init; }
}
