using System.Reflection;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The live suite (<c>tests/TradeSmart.LiveTests/</c>) stays read-only: no file in it (build output aside) names a
/// method that changes the account or signs in, in any form: a call, a method group, a name in a string (reflection),
/// with or without the <c>Async</c> suffix, with whitespace or generic arguments before the parenthesis. The escape
/// hatch <c>Request</c> / <c>RequestAsync</c> is refused too, since it can send any endpoint. The live-order driver's
/// folders (<c>tests/TradeSmart.LiveDriver</c>, <c>tests/TradeSmart.LiveDriver.Offline</c>) are their own allowed place,
/// outside the live suite and scanned by <c>DriverScanTests</c>.
/// </summary>
public sealed class LiveScanTests
{
    /// <summary>The methods the live suite never names (each also with <c>Async</c>).</summary>
    internal static readonly string[] ForbiddenMethods =
    [
        "PlaceOrder", "PlaceSlicedOrder", "ModifyOrder", "CancelOrder", "ExitOrder",
        "PlaceGtt", "ModifyGtt", "CancelGtt", "PlaceOco", "ModifyOco", "CancelOco",
        "GenerateSession", "Request",
    ];

    /// <summary>
    /// A forbidden name as a whole identifier: <c>PlaceOrder</c> and <c>PlaceOrderAsync</c> match, while
    /// <c>PlaceOrderParams</c> or <c>RequestValidationException</c> (other identifiers) do not. Matching the bare
    /// identifier (not only <c>Name(</c>) catches method groups, <c>nameof</c>, reflection by name and a parenthesis
    /// on the next line.
    /// </summary>
    private static readonly Regex Forbidden = new(
        @"(?<![\p{L}\p{Nd}_])(?:" + string.Join('|', ForbiddenMethods) + @")(?:Async)?(?![\p{L}\p{Nd}_])",
        RegexOptions.CultureInvariant);

    /// <summary>A unicode escape in an identifier (<c>PlaceOrder</c>), which would hide a name from the scan.</summary>
    private static readonly Regex UnicodeEscape = new(@"\\[uU][0-9A-Fa-f]{4}");

    /// <summary>The live suite's folder.</summary>
    private static string LiveFolder => Path.Combine(RepoPaths.SdkRoot, "tests", "TradeSmart.LiveTests");

    /// <summary>The forbidden names found in <paramref name="source"/>, as the matched texts.</summary>
    internal static IReadOnlyList<string> Offences(string source) =>
        [
            .. Forbidden.Matches(source).Select(match => match.Value),
            .. UnicodeEscape.Matches(source).Select(match => match.Value),
        ];

    /// <summary>Every file under <paramref name="folder"/> but <c>bin/</c> and <c>obj/</c>, relative, sorted.</summary>
    internal static IReadOnlyList<string> Files(string folder) =>
        [.. Directory
            .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path))
            .Where(path => Path.GetDirectoryName(path)?.Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj"))
            .Order(StringComparer.Ordinal)];

    /// <summary>The offences of every scanned file under <paramref name="folder"/>, as <c>path: match</c>.</summary>
    internal static IReadOnlyList<string> ScanFolder(string folder) =>
        [.. Files(folder)
            .SelectMany(path => Offences(File.ReadAllText(Path.Combine(folder, path))).Select(found => $"{path}: {found}"))];

    [Fact]
    public void TheLiveSuiteCallsOnlyReadMethods()
    {
        Assert.True(Directory.Exists(LiveFolder), "no live suite at " + LiveFolder);
        IReadOnlyList<string> files = Files(LiveFolder);
        // Not vacuous: the suite itself and its project are among the files scanned.
        Assert.Contains("ReadOnlyLiveTests.cs", files);
        Assert.Contains("TradeSmart.LiveTests.csproj", files);
        Assert.Empty(ScanFolder(LiveFolder));
    }

    /// <summary>
    /// The live suite is never part of a default run: it is not a project of <c>TradeSmart.slnx</c> (the solution-level
    /// format, build and test commands leave it out; the gate lines name it explicitly), and of the compose services only
    /// <c>live</c> receives the opt-in variable.
    /// </summary>
    [Fact]
    public void TheLiveSuiteIsOutsideTheSolutionAndOnlyTheLiveServiceGetsTheOptIn()
    {
        string solution = File.ReadAllText(Path.Combine(RepoPaths.SdkRoot, "TradeSmart.slnx"));
        Assert.Contains("tests/TradeSmart.Tests/TradeSmart.Tests.csproj", solution, StringComparison.Ordinal);
        Assert.DoesNotContain("TradeSmart.LiveTests", solution, StringComparison.Ordinal);

        string[] compose = File.ReadAllLines(Path.Combine(RepoPaths.SdkRoot, "compose.yaml"));
        // Outside comments, the opt-in appears once: in the live service's own environment.
        string[] optIn = [.. compose.Where(line => !line.TrimStart().StartsWith('#') && line.Contains("TRADESMART_LIVE_TESTS", StringComparison.Ordinal))];
        Assert.Equal(["      TRADESMART_LIVE_TESTS:"], optIn);
        int live = Array.IndexOf(compose, "  live:");
        int at = Array.IndexOf(compose, "      TRADESMART_LIVE_TESTS:");
        Assert.InRange(live, 0, at - 1);
        Assert.DoesNotContain(compose[(live + 1)..at], line => line.Length > 2 && line[2] != ' ' && !line.TrimStart().StartsWith('#'));
        Assert.Contains(compose, line => line.Contains("dotnet restore tests/TradeSmart.LiveTests", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("var id = client.PlaceOrder(parameters);")]
    [InlineData("string id = await client.PlaceOrderAsync(parameters, ct);")]
    [InlineData("client . CancelGtt ( id );")]
    [InlineData("client.ModifyOrder\n    (id, parameters);")]
    [InlineData("Func<string, Product, CancellationToken, string> exit = client.ExitOrder;")]
    [InlineData("var place = client.PlaceSlicedOrderAsync;")]
    [InlineData("client.PlaceGtt(p); client.ModifyGtt(id, m);")]
    [InlineData("await client.PlaceOcoAsync(p); await client.ModifyOcoAsync(id, m); client.CancelOco(id);")]
    [InlineData("client.CancelOrder(id);")]
    [InlineData("AccessToken token = client.GenerateSession(code);")]
    [InlineData("object? result = client.Request(\"Endpoint\", payload, new RequestParams());")]
    [InlineData("object? result = await client.RequestAsync(\"Endpoint\", payload, parameters);")]
    [InlineData("typeof(TradeSmart).GetMethod(\"PlaceOrder\")!.Invoke(client, args);")]
    [InlineData("string name = nameof(TradeSmart.CancelOrderAsync);")]
    [InlineData("client.@PlaceOrder(parameters);")]
    [InlineData("client.Place\\u004Frder(parameters);")]
    public void APlantedStateChangingCallIsFound(string source)
    {
        Assert.NotEmpty(Offences(source));
    }

    /// <summary>Every forbidden name, sync and <c>Async</c>, as a call, a method group and a call split over lines.</summary>
    public static TheoryData<string> EveryForbiddenNameInEveryForm()
    {
        var data = new TheoryData<string>();
        foreach (string name in ForbiddenMethods)
        {
            foreach (string suffix in new[] { "", "Async" })
            {
                data.Add($"client.{name}{suffix}(argument);");
                data.Add($"var method = client.{name}{suffix};");
                data.Add($"Func<object> method = client.{name}{suffix} ;");
                data.Add($"await client.{name}{suffix}\n    (argument);");
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryForbiddenNameInEveryForm))]
    public void EveryForbiddenNameIsFoundInEveryForm(string source)
    {
        Assert.Single(Offences(source));
    }

    /// <summary>The client's read methods (each also with <c>Async</c>): the live suite may call these.</summary>
    internal static readonly string[] ReadMethods =
    [
        "Profile", "Margins", "Positions", "Holdings", "Orders", "OrderHistory", "Trades", "OrderMargin",
        "PendingGtts", "TriggeredGtts", "GttAlertTypes", "SearchInstruments", "Quote", "SecurityInfo", "OptionChain",
        "HistoricalData", "DailyHistory", "Instruments", "DownloadInstruments", "OptionGreeks", "OptionChainSnapshot", "Buildup",
    ];

    /// <summary>The client's public methods that send nothing (construction, the login URL, the token, the redacted text, disposal).</summary>
    internal static readonly string[] LocalMethods = ["FromEnv", "LoginUrl", "SetAccessToken", "ToString", "Dispose", "DisposeAsync"];

    /// <summary>
    /// The stream's public methods. None changes the account or signs in, and the live suite may call any; the list pins
    /// them, so a method added later (an order over the stream, say) fails <see cref="EveryStreamMethodIsClassified"/>
    /// until someone decides whether it belongs here or in <see cref="ForbiddenMethods"/>.
    /// </summary>
    internal static readonly string[] StreamMethods =
    [
        "FromClient", "FromEnv", "Start", "StartAsync", "Stop", "StopAsync", "RunForever", "RunForeverAsync",
        "ReadAllAsync", "Snapshot", "OptionChain", "OptionChainAsync",
        "SubscribeTouchline", "SubscribeTouchlineAsync", "UnsubscribeTouchline", "UnsubscribeTouchlineAsync",
        "SubscribeDepth", "SubscribeDepthAsync", "UnsubscribeDepth", "UnsubscribeDepthAsync",
        "SubscribeOrders", "SubscribeOrdersAsync", "UnsubscribeOrders", "UnsubscribeOrdersAsync",
        "SubscribePositions", "SubscribePositionsAsync", "UnsubscribePositions", "UnsubscribePositionsAsync",
        "ToString", "Dispose", "DisposeAsync",
    ];

    /// <summary>The public methods <see cref="TradeSmart"/> declares (no property accessors), by name.</summary>
    private static SortedSet<string> ClientMethods() => PublicMethods(typeof(TradeSmart));

    /// <summary>The public methods <paramref name="type"/> declares (no property or event accessors), by name.</summary>
    private static SortedSet<string> PublicMethods(Type type) =>
        new(
            type
                .GetMethods(BindingFlags.Public | BindingFlags.Instance
                    | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName)
                .Select(method => method.Name),
            StringComparer.Ordinal);

    /// <summary>Every public stream method is in <see cref="StreamMethods"/>, and none is a forbidden name.</summary>
    [Fact]
    public void EveryStreamMethodIsClassified()
    {
        SortedSet<string> methods = PublicMethods(typeof(Streaming.TradeSmartStream));

        Assert.Equal(new SortedSet<string>(StreamMethods, StringComparer.Ordinal), methods);
        Assert.DoesNotContain(methods, name => Offences(name).Count > 0);
    }

    /// <summary>
    /// Every public client method is classified: forbidden (sync and <c>Async</c>), read (sync and <c>Async</c>) or
    /// local. A method added later (a new write, a logout, saved keys) fails here until someone puts it in one list,
    /// so it can never be allowed in the live suite by default; a renamed one fails too.
    /// </summary>
    [Fact]
    public void EveryClientMethodIsClassified()
    {
        SortedSet<string> classified = new(
            [.. ForbiddenMethods, .. ForbiddenMethods.Select(name => name + "Async"),
             .. ReadMethods, .. ReadMethods.Select(name => name + "Async"), .. LocalMethods],
            StringComparer.Ordinal);
        SortedSet<string> methods = ClientMethods();
        Assert.Empty(methods.Except(classified)); // unclassified: put each in a list
        Assert.Empty(classified.Except(methods)); // listed but no longer a client method
        Assert.Empty(ForbiddenMethods.Intersect(ReadMethods));
    }

    /// <summary>Every read method, sync and <c>Async</c>, and every local method, as a call: never flagged.</summary>
    public static TheoryData<string> EveryReadMethod()
    {
        var data = new TheoryData<string>();
        foreach (string name in ReadMethods.SelectMany(name => new[] { name, name + "Async" }).Concat(LocalMethods))
        {
            data.Add($"var result = client.{name}(argument);");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryReadMethod))]
    public void EveryReadMethodIsAllowed(string source)
    {
        Assert.Empty(Offences(source));
    }

    [Theory]
    [InlineData("var orders = client.Orders(); var history = await client.OrderHistoryAsync(id);")]
    [InlineData("var margin = client.OrderMargin(parameters); var other = await client.OrderMarginAsync(parameters, ct);")]
    [InlineData("var gtts = client.PendingGtts(); var fired = client.TriggeredGtts(); var types = client.GttAlertTypes();")]
    [InlineData("catch (RequestValidationException) { }")]
    [InlineData("var parameters = new PlaceOrderParams(); // a record, not a call")]
    [InlineData("var chain = stream.OptionChain(Exchange.NFO, \"NIFTY\", parameters);")]
    [InlineData("stream.SubscribeTouchline(key); await stream.SubscribeTouchlineAsync(key);")]
    public void ReadMethodsAreAllowed(string source)
    {
        Assert.Empty(Offences(source));
    }

    /// <summary>
    /// The live-order driver (<c>tests/TradeSmart.LiveDriver</c>) and its test-only offline twin
    /// (<c>tests/TradeSmart.LiveDriver.Offline</c>) make the state-changing calls by design, so they are their own allowed
    /// place, with their own rules (<c>DriverScanTests</c>): folders beside the live suite, never inside it, and the live
    /// suite names neither of them, so the ban above still covers every file the read-only suite builds from.
    /// </summary>
    [Fact]
    public void TheDriverFoldersAreTheirOwnAllowedPlaceOutsideTheLiveSuite()
    {
        string live = Path.GetFullPath(LiveFolder) + Path.DirectorySeparatorChar;
        foreach (string name in new[] { "TradeSmart.LiveDriver", "TradeSmart.LiveDriver.Offline" })
        {
            string folder = Path.GetFullPath(Path.Combine(RepoPaths.SdkRoot, "tests", name));
            Assert.True(Directory.Exists(folder), "no folder " + folder);
            Assert.False(folder.StartsWith(live, StringComparison.Ordinal), name + " is inside the live suite");
        }

        // Not vacuous: the scan finds the driver's writes in its own folder.
        Assert.NotEmpty(ScanFolder(Path.Combine(RepoPaths.SdkRoot, "tests", "TradeSmart.LiveDriver")));
        Assert.DoesNotContain(
            Files(LiveFolder),
            path => File.ReadAllText(Path.Combine(LiveFolder, path)).Contains("LiveDriver", StringComparison.Ordinal));
        Assert.Empty(ScanFolder(LiveFolder));
    }

    [Fact]
    public void APlantedFileIsFoundAndBuildOutputIsSkipped()
    {
        using var environment = TestEnvironment.Create();
        string folder = Path.Combine(environment.Root, "suite");
        Directory.CreateDirectory(Path.Combine(folder, "Nested"));
        Directory.CreateDirectory(Path.Combine(folder, "bin"));
        Directory.CreateDirectory(Path.Combine(folder, "obj"));
        File.WriteAllText(Path.Combine(folder, "Clean.cs"), "var orders = client.Orders();");
        File.WriteAllText(Path.Combine(folder, "Nested", "Planted.cs"), "client.CancelOrder(id);");
        File.WriteAllText(Path.Combine(folder, "notes.json"), "{ \"call\": \"ModifyGttAsync\" }");
        File.WriteAllText(Path.Combine(folder, "bin", "Generated.cs"), "client.PlaceOrder(p);");
        File.WriteAllText(Path.Combine(folder, "obj", "Generated.cs"), "client.PlaceOrder(p);");

        Assert.Equal(
            [Path.Combine("Nested", "Planted.cs") + ": CancelOrder", "notes.json: ModifyGttAsync"],
            ScanFolder(folder));
    }
}
