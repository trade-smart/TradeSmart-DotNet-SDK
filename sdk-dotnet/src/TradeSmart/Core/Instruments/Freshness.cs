using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TradeSmartOnline.Sdk.Core.Logging;

namespace TradeSmartOnline.Sdk.Core.Instruments;

/// <summary>What a download call does (contract §8.2).</summary>
internal enum FreshnessAction
{
    /// <summary>Download the file in full: there is none, or <c>Force</c>.</summary>
    Full,

    /// <summary>Use the saved file; send nothing.</summary>
    UseCached,

    /// <summary>Ask the server whether the file changed (<c>If-Modified-Since</c>).</summary>
    Conditional,
}

/// <summary>The freshness decision for one saved file.</summary>
/// <param name="Action">What to do.</param>
/// <param name="IfModifiedSince">The <c>If-Modified-Since</c> value of a <see cref="FreshnessAction.Conditional"/> request (the file's modification time), else <see langword="null"/>.</param>
internal readonly record struct FreshnessDecision(FreshnessAction Action, string? IfModifiedSince);

/// <summary>
/// Script-master freshness (contract §8.2; Python <c>instruments._request_headers</c>): the last daily refresh, the
/// <c>.checked</c> sidecar, the decision whether a request is due, the HTTP dates and the atomic file writer the download
/// uses.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>No file, or <c>Force</c>: a full download.</item>
/// <item>A file modified at or after the last daily refresh (<c>script_master_refresh_time</c> IST today, or yesterday
/// before that time): used, no request.</item>
/// <item>An older file whose server check (the sidecar) is less than <c>script_master_recheck_minutes</c> old: used, no
/// request. A sidecar that is unreadable, not ASCII, not an ISO 8601 stamp, without a zone, or in the future counts as no
/// check.</item>
/// <item>Otherwise a conditional GET with <c>If-Modified-Since</c> = the file's modification time.</item>
/// </list>
/// </remarks>
internal static partial class Freshness
{
    /// <summary>India Standard Time, where the daily refresh time is given.</summary>
    private static readonly TimeSpan Ist = new(5, 30, 0);

    /// <summary>Whether <paramref name="file"/> needs a request at <paramref name="now"/>.</summary>
    /// <param name="file">The saved script master.</param>
    /// <param name="force">The caller's <c>Force</c>.</param>
    /// <param name="config">The refresh time and the re-check window.</param>
    /// <param name="now">The clock's time.</param>
    /// <returns>The decision.</returns>
    public static FreshnessDecision Decide(string file, bool force, ClientConfig config, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(config);
        DateTimeOffset? modified = ModifiedTime(file);
        if (force || modified is not { } stamp)
        {
            return new FreshnessDecision(FreshnessAction.Full, null);
        }

        if (stamp >= LastRefresh(now, config.ScriptMasterRefreshTime))
        {
            return new FreshnessDecision(FreshnessAction.UseCached, null);
        }

        if (LastChecked(file) is { } checkedAt)
        {
            TimeSpan age = now - checkedAt;
            if (age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(config.ScriptMasterRecheckMinutes))
            {
                return new FreshnessDecision(FreshnessAction.UseCached, null);
            }
        }

        return new FreshnessDecision(FreshnessAction.Conditional, HttpDate(stamp));
    }

    /// <summary>The most recent daily refresh at or before <paramref name="now"/>.</summary>
    /// <param name="now">The time.</param>
    /// <param name="refreshTime"><c>HH:MM</c>, IST (validated by the configuration).</param>
    /// <returns>The refresh instant, with the IST offset.</returns>
    public static DateTimeOffset LastRefresh(DateTimeOffset now, string refreshTime)
    {
        ArgumentNullException.ThrowIfNull(refreshTime);
        var at = TimeSpan.ParseExact(refreshTime, @"hh\:mm", CultureInfo.InvariantCulture);
        DateTimeOffset local = now.ToOffset(Ist);
        var today = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, Ist).Add(at);
        return now < today ? today.AddDays(-1) : today;
    }

    /// <summary>The modification time of <paramref name="file"/> when it is a regular file.</summary>
    /// <param name="file">The file.</param>
    /// <returns>The time (UTC), or <see langword="null"/> when there is no such file.</returns>
    public static DateTimeOffset? ModifiedTime(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="file"/> is a regular file now.</summary>
    /// <param name="file">The file.</param>
    /// <returns><see langword="true"/> when it exists and is not a folder.</returns>
    public static bool IsFile(string file) => File.Exists(file);

    /// <summary>The sidecar of <paramref name="file"/>: <c>&lt;file&gt;.checked</c>.</summary>
    /// <param name="file">The saved script master.</param>
    /// <returns>The sidecar's path.</returns>
    public static string CheckedPath(string file) => file + ".checked";

    /// <summary>When the server was last checked for <paramref name="file"/>.</summary>
    /// <param name="file">The saved script master.</param>
    /// <returns>
    /// The instant, or <see langword="null"/> when the sidecar is missing, unreadable, not ASCII, not an ISO 8601 stamp
    /// (date, <c>T</c> or a space, <c>HH:MM</c>, optional seconds and fraction) or has no zone.
    /// </returns>
    public static DateTimeOffset? LastChecked(string file)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(CheckedPath(file));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // missing, a folder, unreadable
        }

        if (bytes.Any(b => b > 0x7F))
        {
            return null; // not ASCII
        }

        Match match = Stamp().Match(Encoding.ASCII.GetString(bytes).Trim());
        if (!match.Success
            || !DateTime.TryParseExact(
                match.Groups["date"].Value + "T" + match.Groups["hm"].Value + ":"
                + (match.Groups["s"].Success ? match.Groups["s"].Value : "00"),
                "yyyy-MM-dd'T'HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime local))
        {
            return null; // also a day or time out of range, such as month 13
        }

        string fraction = match.Groups["f"].Success ? match.Groups["f"].Value : "";
        long ticks = fraction.Length == 0
            ? 0
            : long.Parse(fraction.PadRight(7, '0')[..7], NumberStyles.None, CultureInfo.InvariantCulture);
        TimeSpan offset = TimeSpan.Zero;
        string zone = match.Groups["zone"].Value;
        if (zone is not ("Z" or "z"))
        {
            string digits = zone[1..].Replace(":", "", StringComparison.Ordinal);
            int hours = int.Parse(digits[..2], NumberStyles.None, CultureInfo.InvariantCulture);
            int minutes = digits.Length > 2 ? int.Parse(digits[2..], NumberStyles.None, CultureInfo.InvariantCulture) : 0;
            if (hours > 23 || minutes > 59)
            {
                return null;
            }

            offset = new TimeSpan(hours, minutes, 0);
            if (zone[0] == '-')
            {
                offset = -offset;
            }
        }

        try
        {
            return new DateTimeOffset(DateTime.SpecifyKind(local.AddTicks(ticks) - offset, DateTimeKind.Utc));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null; // beyond the calendar's range once the offset is applied
        }
    }

    /// <summary>
    /// <paramref name="now"/> as the sidecar holds it: UTC ISO 8601 with a <c>+00:00</c> zone, and six fraction digits
    /// only when there is a fraction (Python's <c>isoformat()</c>; finer digits are dropped).
    /// </summary>
    /// <param name="now">The time.</param>
    /// <returns>Such as <c>2026-11-10T04:30:00+00:00</c>.</returns>
    public static string FormatStamp(DateTimeOffset now)
    {
        DateTime utc = now.UtcDateTime;
        long micros = utc.Ticks % TimeSpan.TicksPerSecond / 10;
        string text = utc.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        return text + (micros == 0 ? "" : "." + micros.ToString("D6", CultureInfo.InvariantCulture)) + "+00:00";
    }

    /// <summary>Records <paramref name="now"/> as the last server check of <paramref name="file"/>; never fails the call.</summary>
    /// <param name="file">The saved script master.</param>
    /// <param name="now">The time.</param>
    /// <param name="log">Where a failure is noted (Debug, <c>tradesmart.instruments</c>).</param>
    public static void MarkChecked(string file, DateTimeOffset now, SdkLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        try
        {
            byte[] stamp = Encoding.ASCII.GetBytes(FormatStamp(now));
            WriteAtomic(CheckedPath(file), stream => stream.Write(stamp));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.Write(LogCategory.Instruments, LogLevel.Debug, "Could not record the check time of " + Path.GetFileName(file));
        }
    }

    /// <summary>An HTTP date (<c>If-Modified-Since</c>), whole seconds.</summary>
    /// <param name="instant">The time.</param>
    /// <returns>Such as <c>Mon, 09 Nov 2026 01:30:00 GMT</c>.</returns>
    public static string HttpDate(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);

    /// <summary>A <c>Last-Modified</c> value.</summary>
    /// <param name="text">The header value, or <see langword="null"/>.</param>
    /// <returns>The instant, or <see langword="null"/> when absent or not an HTTP date.</returns>
    public static DateTimeOffset? ParseHttpDate(string? text)
    {
        if (text is null || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        if (DateTimeOffset.TryParseExact(
            trimmed, "r", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTimeOffset exact))
        {
            return exact;
        }

        return DateTimeOffset.TryParse(
            trimmed,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset lenient)
            ? lenient
            : null;
    }

    /// <summary>
    /// Writes <paramref name="target"/> atomically: <paramref name="content"/> fills a new temp file in the same folder
    /// (<c>&lt;name&gt;.&lt;random&gt;.tmp</c>), which is then moved over the target. The folder is created when needed;
    /// the temp file is removed on any failure, also one thrown by <paramref name="content"/>.
    /// </summary>
    /// <param name="target">The file.</param>
    /// <param name="content">Writes the content to the (empty) temp file.</param>
    /// <exception cref="IOException">The file cannot be written.</exception>
    public static void WriteAtomic(string target, Action<Stream> content)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(content);
        string full = Path.GetFullPath(target);
        string folder = Path.GetDirectoryName(full) ?? throw new IOException("the file has no folder");
        Directory.CreateDirectory(folder);
        string temp = Path.Join(folder, Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                content(stream);
            }

            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temp); // a no-op once moved
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The original failure, if any, is the one that matters.
            }
        }
    }

    /// <summary>A sidecar stamp: date, <c>T</c> or a space, <c>HH:MM</c>, optional seconds and fraction, and a zone.</summary>
    [GeneratedRegex(
        @"\A(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})[T ](?<hm>[0-9]{2}:[0-9]{2})(?::(?<s>[0-9]{2})(?:\.(?<f>[0-9]{1,9}))?)?(?<zone>Z|z|[+-][0-9]{2}(?::?[0-9]{2})?)\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Stamp();
}
