using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The script-master parts on their own (contract §8): the cache folder per platform, the sidecar stamp,
/// the last daily refresh, the HTTP dates, the zip member choice and the parsed-row index.
/// </summary>
public sealed class InstrumentsUnitTests
{
    private static readonly char Sep = Path.DirectorySeparatorChar;

    // ---- the download gate ---------------------------------------------------------------------------

    [Fact]
    public void TheDownloadGateComparesPathsAsTheFileSystemDoes()
    {
        StringComparer windows = ScriptMaster.PathComparer(windows: true);
        StringComparer unix = ScriptMaster.PathComparer(windows: false);

        Assert.True(windows.Equals(@"C:\Data\NSE_symbols.txt", @"c:\data\NSE_SYMBOLS.TXT"));
        Assert.Equal(windows.GetHashCode(@"C:\Data\NSE_symbols.txt"), windows.GetHashCode(@"c:\data\NSE_SYMBOLS.TXT"));
        Assert.False(unix.Equals("/data/NSE_symbols.txt", "/Data/NSE_symbols.txt"));
    }

    // ---- the cache folder ----------------------------------------------------------------------------

    [Fact]
    public void TheWindowsCacheFolderIsUnderLocalAppData()
    {
        using var env = TestEnvironment.Create(null, Platform.Windows);

        Assert.Equal(Path.Combine(env.Get("LOCALAPPDATA")!, "tradesmart", "Cache"), CacheFolder.Resolve(env));
    }

    [Fact]
    public void WithoutLocalAppDataTheWindowsCacheFolderIsUnderTheProfile()
    {
        using var env = TestEnvironment.Create(
            new Dictionary<string, string?> { ["LOCALAPPDATA"] = null }, Platform.Windows);

        Assert.Equal(
            Path.Combine(env.Get("USERPROFILE")!, "AppData", "Local", "tradesmart", "Cache"), CacheFolder.Resolve(env));
    }

    [Fact]
    public void TheWindowsFoldersTakeBackslashesOnAnyHost()
    {
        using var env = TestEnvironment.Create(
            new Dictionary<string, string?> { ["LOCALAPPDATA"] = "/data\\local" }, Platform.Windows);

        // A rooted path without a drive takes the drive of the folder it is resolved against: the environment's
        // current folder, as CacheFolder does (not the test process's, which may be on another drive on Windows).
        Assert.Equal(
            Path.GetFullPath($"{Sep}data{Sep}local{Sep}tradesmart{Sep}Cache", env.CurrentDirectory), CacheFolder.Resolve(env));
    }

    [Fact]
    public void ThePosixCacheFolderIsUnderXdgCacheHome()
    {
        using var env = TestEnvironment.Create(
            new Dictionary<string, string?> { ["XDG_CACHE_HOME"] = "/xdg/cache" }, Platform.Posix);

        Assert.Equal(Path.GetFullPath("/xdg/cache/tradesmart", env.CurrentDirectory), CacheFolder.Resolve(env));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("relative/cache")]
    public void WithoutAnAbsoluteXdgCacheHomeThePosixFolderIsUnderTheHome(string? xdg)
    {
        using var env = TestEnvironment.Create(
            new Dictionary<string, string?> { ["XDG_CACHE_HOME"] = xdg }, Platform.Posix);

        Assert.Equal(Path.Combine(env.Get("HOME")!, ".cache", "tradesmart"), CacheFolder.Resolve(env));
    }

    [Theory]
    [InlineData(false, "HOME")]
    [InlineData(true, "USERPROFILE")]
    public void WithoutAHomeTheCacheFolderIsAConfigurationError(bool windows, string variable)
    {
        using var env = TestEnvironment.Create(
            new Dictionary<string, string?> { ["HOME"] = null, ["USERPROFILE"] = null, ["XDG_CACHE_HOME"] = null, ["LOCALAPPDATA"] = null },
            windows ? Platform.Windows : Platform.Posix);

        ConfigurationException error = Assert.Throws<ConfigurationException>(() => CacheFolder.Resolve(env));

        Assert.Contains(variable, error.Message, StringComparison.Ordinal);
        Assert.Contains("instruments_dir", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTargetIsTheExchangeFileInTheChosenFolder()
    {
        using var env = TestEnvironment.Create(null, Platform.Posix);
        ClientConfig config = new ClientConfig { InstrumentsDir = "~" }.Validate();

        Assert.Equal(Path.Combine(env.Get("HOME")!, "MCX_symbols.txt"), CacheFolder.Target("MCX", null, config, env));
        Assert.Equal(
            Path.Combine(env.CurrentDirectory, "here", "MCX_symbols.txt"), CacheFolder.Target("MCX", "here", config, env));
        Assert.Equal(
            Path.Combine(CacheFolder.Resolve(env), "MCX_symbols.txt"),
            CacheFolder.Target("MCX", null, ClientConfig.Default, env));
    }

    // ---- freshness -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("2026-11-10T04:30:00+00:00", "2026-11-10T04:30:00Z")]
    [InlineData("2026-11-10T04:30:00Z", "2026-11-10T04:30:00Z")]
    [InlineData("2026-11-10T10:00:00+05:30", "2026-11-10T04:30:00Z")]
    [InlineData("2026-11-10T04:30:00.123456+00:00", "2026-11-10T04:30:00.123456Z")]
    [InlineData("2026-11-10 04:30+00:00", "2026-11-10T04:30:00Z")]
    [InlineData(" 2026-11-10T04:30:00+0000\n", "2026-11-10T04:30:00Z")]
    [InlineData("2026-11-10T04:30:00", null)]
    [InlineData("yesterday", null)]
    [InlineData("2026-13-10T04:30:00+00:00", null)]
    [InlineData("", null)]
    public void TheSidecarStampNeedsAZone(string text, string? expected)
    {
        using var env = TestEnvironment.Create();
        string file = Path.Combine(env.Root, "NSE_symbols.txt");
        File.WriteAllText(file + ".checked", text);

        DateTimeOffset? read = Freshness.LastChecked(file);

        Assert.Equal(expected is null ? null : DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), read);
    }

    [Fact]
    public void ANonAsciiOrMissingSidecarIsNoCheck()
    {
        using var env = TestEnvironment.Create();
        string file = Path.Combine(env.Root, "NSE_symbols.txt");

        Assert.Null(Freshness.LastChecked(file));
        File.WriteAllBytes(file + ".checked", [.. Encoding.ASCII.GetBytes("2026-11-10T04:30:00+00:00"), 0xC3, 0xA9]);
        Assert.Null(Freshness.LastChecked(file));
    }

    [Theory]
    [InlineData("2026-11-10T04:30:00Z", "2026-11-10T04:30:00+00:00")]
    [InlineData("2026-11-10T04:30:00.5Z", "2026-11-10T04:30:00.500000+00:00")]
    [InlineData("2026-11-10T10:00:00.0000019+05:30", "2026-11-10T04:30:00.000001+00:00")]
    public void TheSidecarStampIsPythonsIsoFormatInUtc(string now, string expected) =>
        Assert.Equal(expected, Freshness.FormatStamp(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("2026-11-10T06:59:59+05:30", "07:00", "2026-11-09T07:00:00+05:30")]
    [InlineData("2026-11-10T07:00:00+05:30", "07:00", "2026-11-10T07:00:00+05:30")]
    [InlineData("2026-11-10T01:00:00+00:00", "07:00", "2026-11-09T07:00:00+05:30")]
    [InlineData("2026-11-10T01:30:00+00:00", "07:00", "2026-11-10T07:00:00+05:30")]
    [InlineData("2026-11-09T20:00:00+00:00", "07:00", "2026-11-09T07:00:00+05:30")]
    [InlineData("2026-11-10T09:00:00+05:30", "08:15", "2026-11-10T08:15:00+05:30")]
    public void TheLastRefreshIsInIst(string now, string refresh, string expected)
    {
        var at = DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(
            DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            Freshness.LastRefresh(at, refresh));
    }

    [Fact]
    public void HttpDatesAreRfc1123InGmt()
    {
        var instant = new DateTimeOffset(2026, 11, 9, 7, 0, 0, 500, TimeSpan.FromHours(5.5));

        Assert.Equal("Mon, 09 Nov 2026 01:30:00 GMT", Freshness.HttpDate(instant));
        Assert.Equal(
            new DateTimeOffset(2026, 11, 9, 1, 30, 0, TimeSpan.Zero), Freshness.ParseHttpDate("Mon, 09 Nov 2026 01:30:00 GMT"));
        Assert.Null(Freshness.ParseHttpDate("not a date"));
        Assert.Null(Freshness.ParseHttpDate(null));
        Assert.Null(Freshness.ParseHttpDate(" "));
    }

    // ---- unzip ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("NSE", "nse_SYMBOLS.TXT")]
    [InlineData("NFO", "folder/../NFO_symbols.txt")]
    [InlineData("MCX", "first.txt")]
    public void TheTextMemberIsChosenByItsExchangePrefixElseTheFirst(string code, string expectedMember)
    {
        byte[] zip = ZipFiles.Of(
            ("readme.md", "not text"),
            ("dir/", ""),
            ("first.txt", "first.txt"),
            ("nse_SYMBOLS.TXT", "nse_SYMBOLS.TXT"),
            ("folder/../NFO_symbols.txt", "folder/../NFO_symbols.txt"));
        using var output = new MemoryStream();

        Unzip.ExtractTextMember(zip, code, output);

        Assert.Equal(expectedMember, Encoding.UTF8.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData("script master zip contains no .txt file", "only.csv")]
    [InlineData("script master zip contains no .txt file", null)]
    public void AZipWithoutATextMemberIsAParseError(string message, string? member)
    {
        byte[] zip = member is null ? ZipFiles.Of() : ZipFiles.Of((member, "x"));

        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Unzip.ExtractTextMember(zip, "NSE", new MemoryStream()));

        Assert.Equal(message, error.Message);
        Assert.Equal(200, error.HttpStatus);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a zip at all")]
    [InlineData("PK\u0003\u0004garbage")]
    public void BytesThatAreNotAZipAreAParseError(string body)
    {
        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Unzip.ExtractTextMember(Encoding.Latin1.GetBytes(body), "NSE", new MemoryStream()));

        Assert.Equal("script master response is not a valid zip file", error.Message);
    }

    [Fact]
    public void ADamagedCentralDirectoryIsAParseError()
    {
        // The end record is kept, so the archive opens; the central directory is read only for its entries.
        byte[] zip = ZipFiles.Of(("NSE_symbols.txt", "Exchange,Token\nNSE,22\n"));
        int central = IndexOf(zip, [0x50, 0x4B, 0x01, 0x02]);
        Assert.True(central > 0);
        zip[central + 2] = 0x7F;

        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Unzip.ExtractTextMember(zip, "NSE", new MemoryStream()));

        Assert.Equal("script master response is not a valid zip file", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADamagedMemberIsAParseError(bool deflated)
    {
        // Deflated: the compressed data is overwritten with bytes no deflate stream starts with. Stored: one data byte
        // changes, so only the CRC tells.
        string text = string.Concat(Enumerable.Repeat("NSE,22,1,ACC,ACC-EQ,EQ,0.05,\n", 200));
        byte[] zip = Zip(text, deflated ? System.IO.Compression.CompressionLevel.Optimal : System.IO.Compression.CompressionLevel.NoCompression);
        int local = IndexOf(zip, [0x50, 0x4B, 0x03, 0x04]);
        int data = local + 30 + BitConverter.ToUInt16(zip, local + 26) + BitConverter.ToUInt16(zip, local + 28);
        if (deflated)
        {
            Array.Fill(zip, (byte)0xFF, data, 8);
        }
        else
        {
            zip[data + 5] ^= 0x01;
        }

        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Unzip.ExtractTextMember(zip, "NSE", new MemoryStream()));

        Assert.Equal("script master response is not a valid zip file", error.Message);
    }

    [Fact]
    public void AMemberThatInflatesPastTheLimitIsAParseError()
    {
        byte[] zip = ZipFiles.OfBytes(("NSE_symbols.txt", new byte[10_000]));

        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Unzip.ExtractTextMember(zip, "NSE", new MemoryStream(), limit: 9_999));

        Assert.Contains("limit", error.Message, StringComparison.Ordinal);
        Unzip.ExtractTextMember(zip, "NSE", new MemoryStream(), limit: 10_000);
    }

    // ---- the row index -------------------------------------------------------------------------------

    private const string Nfo =
        "Exchange,Token,LotSize,Symbol,TradingSymbol,Expiry,Instrument,OptionType,StrikePrice,TickSize,\n"
        + "NFO,1,75,NIFTY,NIFTY26NOV24000CE,27-NOV-2026,OPTIDX,CE,24000,0.05,\n"
        + "NFO,2,75,NIFTY,NIFTY26NOVFUT,27-NOV-2026,FUTIDX,XX,0,0.05,\n"
        + "NFO,3,75,NIFTY,NIFTY26DECFUT,25-DEC-2026,FUTIDX,XX,0,0.05,\n"
        + "NFO,4,75,NIFTY,NIFTY26NOV24000CE,27-NOV-2026,OPTIDX,CE,24000,0.05,\n"
        + "NFO,5,75,NIFTY,NIFTY26NOV24000PE,27-NOV-2026,optidx,PE,24000,0.05,\n"
        + "NFO,6,1,ACC,ACC-EQ,,EQ,,,0.05,\n";

    [Fact]
    public void TheIndexKeepsOptionsFuturesAndInstrumentsInFileOrder()
    {
        using var env = TestEnvironment.Create();
        string file = Write(env, Nfo);
        var cache = new RowCache();

        RowCache.Index index = cache.Get("NFO", file);

        Assert.Equal(6, index.Rows.Count);
        Assert.Equal(["1", "4"], index.OptionRows(" nifty26nov24000ce ").Select(r => r["Token"]));
        Assert.Equal(["5"], index.OptionRows("NIFTY26NOV24000PE").Select(r => r["Token"]));
        Assert.Equal(["2", "3"], index.FutureRows("nifty", "nfo").Select(r => r["Token"]));
        Assert.Equal(["1", "4", "5"], index.OptionSeries("NIFTY", "NFO").Select(r => r["Token"]));
        Assert.Equal("1", index.InstrumentRow("NIFTY26NOV24000CE")!["Token"]);
        Assert.Equal("6", index.InstrumentRow("acc-eq")!["Token"]);
        Assert.Null(index.InstrumentRow("NOPE"));
        Assert.Empty(index.OptionRows("NOPE"));
        Assert.Empty(index.FutureRows("BANKNIFTY", "NFO"));
    }

    [Fact]
    public void TheIndexIsReusedUntilTheFileChangesThenReplaced()
    {
        using var env = TestEnvironment.Create();
        string file = Write(env, Nfo);
        int parses = 0;
        var cache = new RowCache(path =>
        {
            parses++;
            return Parser.Load(path);
        });

        RowCache.Index first = cache.Get("NFO", file);
        RowCache.Index again = cache.Get("NFO", file);
        File.WriteAllText(file, Nfo + "NFO,7,1,X,X-EQ,,EQ,,,0.05,\n");
        RowCache.Index changed = cache.Get("NFO", file);

        Assert.Same(first, again);
        Assert.NotSame(first, changed);
        Assert.Equal(7, changed.Rows.Count);
        Assert.Equal(2, parses);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public async Task ConcurrentFirstCallsParseOnce()
    {
        using var env = TestEnvironment.Create();
        string file = Write(env, Nfo);
        int parses = 0;
        using var release = new ManualResetEventSlim();
        var cache = new RowCache(path =>
        {
            Interlocked.Increment(ref parses);
            release.Wait(TimeSpan.FromSeconds(10));
            return Parser.Load(path);
        });

        Task<RowCache.Index>[] callers =
            [.. Enumerable.Range(0, 4).Select(_ => Task.Run(() => cache.Get("NFO", file), TestContext.Current.CancellationToken))];
        await Task.Delay(200, TestContext.Current.CancellationToken);
        release.Set();
        RowCache.Index[] indexes = await Task.WhenAll(callers);

        Assert.Equal(1, parses);
        Assert.All(indexes, index => Assert.Same(indexes[0], index));
    }

    [Fact]
    public void AFailedParseIsRetriedByTheNextCall()
    {
        using var env = TestEnvironment.Create();
        string file = Write(env, Nfo);
        int parses = 0;
        var cache = new RowCache(path => ++parses == 1 ? throw new IOException("synthetic") : Parser.Load(path));

        Assert.Throws<IOException>(() => cache.Get("NFO", file));
        RowCache.Index index = cache.Get("NFO", file);

        Assert.Equal(6, index.Rows.Count);
        Assert.Equal(2, parses);
    }

    [Fact]
    public void AMissingFileIsFileNotFound()
    {
        using var env = TestEnvironment.Create();

        Assert.Throws<FileNotFoundException>(() => new RowCache().Get("NFO", Path.Combine(env.Root, "NFO_symbols.txt")));
        Assert.Throws<FileNotFoundException>(() => Parser.Load(Path.Combine(env.Root, "NFO_symbols.txt")));
    }

    [Fact]
    public void RowsAreReadOnlyAndEnumerateInHeaderOrder()
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows =
            Parser.Parse(new MemoryStream("B,A,C,A\n1,2\n3,4,5,6,7\n"u8.ToArray()), "x.txt");

        Assert.Equal(["B", "A"], rows[0].Keys);
        Assert.Equal(["B", "A", "C"], rows[1].Keys);
        Assert.Equal("6", rows[1]["A"]);
        Assert.False(rows[0].ContainsKey("C"));
        Assert.False(rows[0].TryGetValue("C", out _));
        Assert.Throws<KeyNotFoundException>(() => rows[0]["C"]);
        Assert.IsNotType<Dictionary<string, string>>(rows[0]);
        Assert.Throws<NotSupportedException>(() => ((IList<IReadOnlyDictionary<string, string>>)rows).Add(rows[0]));
    }

    [Fact]
    public void AFieldOverTheLimitIsNotAValidScriptMaster()
    {
        byte[] text = Encoding.ASCII.GetBytes("A,B\n" + new string('x', 131_073) + ",1\n");

        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Parser.Parse(new MemoryStream(text), "NSE_symbols.txt"));

        Assert.StartsWith("script master file NSE_symbols.txt is not a valid script master (", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AUtf8ErrorAfterACsvErrorIsReportedAsUtf8()
    {
        // The NUL is in the first buffer read, the bad byte far beyond it: found only by reading on after the CSV error.
        byte[] text = [.. Encoding.ASCII.GetBytes("A,B\nx\0y,1\n" + new string('z', 300_000)), 0xFF];

        ResponseParseException error = Assert.Throws<ResponseParseException>(
            () => Parser.Parse(new MemoryStream(text), "NSE_symbols.txt"));

        Assert.Contains("is not valid UTF-8 text", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A,B\n\"x\"y,2\n", "xy")]
    [InlineData("A,B\nx\"y,2\n", "x\"y")]
    [InlineData("A,B\n\"unterminated,2\n", "unterminated,2")]
    [InlineData("A|B\n1|\n", "1")]
    public void CsvFollowsPythonsReader(string text, string firstValue)
    {
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows =
            Parser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)), "x.txt");

        Assert.Equal(firstValue, rows[0]["A"]);
    }

    private static int IndexOf(byte[] haystack, byte[] needle) => haystack.AsSpan().IndexOf(needle);

    private static byte[] Zip(string text, System.IO.Compression.CompressionLevel level)
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream stream = zip.CreateEntry("NSE_symbols.txt", level).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }

        return buffer.ToArray();
    }

    private static string Write(TestEnvironment env, string text)
    {
        string file = Path.Combine(env.Root, "NFO_symbols.txt");
        File.WriteAllText(file, text);
        return file;
    }
}
