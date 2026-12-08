using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.LiveDriver;
using TradeSmartOnline.Sdk.Testing;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit.LiveDriver;

/// <summary>
/// The driver's start-up refusal (specifications/live-driver.md, "Start-up refusal"): without the harness's per-run
/// nonce (<c>TRADESMART_LIVE_DRIVER_RUN</c>) and both order opt-ins (<c>TRADESMART_LIVE_TESTS=1</c>,
/// <c>TRADESMART_LIVE_ORDER_TESTS=1</c>) it exits 2 before any client exists, writing one line to stderr and nothing to
/// stdout. Checked by behaviour (the builder is never called, no request reaches a broker; the built program in a child
/// process with an empty environment) and by a scan of the driver's source, as <see cref="LiveScanTests"/> scans the
/// read-only suite. No test here sets a real opt-in: every environment is a dictionary handed to the code under test.
/// </summary>
public sealed class DriverScanTests
{
    private const string Nonce = DriverTests.Nonce;

    private static string DriverFolder => Path.Combine(RepoPaths.SdkRoot, "tests", "TradeSmart.LiveDriver");

    private static string OfflineFolder => Path.Combine(RepoPaths.SdkRoot, "tests", "TradeSmart.LiveDriver.Offline");

    private static Dictionary<string, string> AllSet() => new(StringComparer.Ordinal)
    {
        [Driver.NonceEnv] = Nonce,
        ["TRADESMART_LIVE_TESTS"] = "1",
        ["TRADESMART_LIVE_ORDER_TESTS"] = "1",
    };

    private static Dictionary<string, string> With(string name, string? value)
    {
        Dictionary<string, string> env = AllSet();
        if (value is null)
        {
            env.Remove(name);
        }
        else
        {
            env[name] = value;
        }

        return env;
    }

    private static readonly Dictionary<string, Func<Dictionary<string, string>>> Refused = new(StringComparer.Ordinal)
    {
        ["nothing set"] = () => new Dictionary<string, string>(StringComparer.Ordinal),
        ["no nonce"] = () => With(Driver.NonceEnv, null),
        ["a blank nonce"] = () => With(Driver.NonceEnv, "  "),
        ["no live opt-in"] = () => With("TRADESMART_LIVE_TESTS", null),
        ["live opt-in true"] = () => With("TRADESMART_LIVE_TESTS", "true"),
        ["live opt-in padded"] = () => With("TRADESMART_LIVE_TESTS", " 1"),
        ["no order opt-in"] = () => With("TRADESMART_LIVE_ORDER_TESTS", null),
        ["order opt-in 0"] = () => With("TRADESMART_LIVE_ORDER_TESTS", "0"),
        ["order opt-in yes"] = () => With("TRADESMART_LIVE_ORDER_TESTS", "yes"),
        ["an order rate of 9"] = () => With(Driver.OrderRateEnv, "9"),
        ["an order rate of 601"] = () => With(Driver.OrderRateEnv, "601"),
        ["an order rate with a sign"] = () => With(Driver.OrderRateEnv, "+200"),
        ["an order rate with a leading zero"] = () => With(Driver.OrderRateEnv, "0200"),
        ["an order rate with a newline"] = () => With(Driver.OrderRateEnv, "200\n"),
        ["an order rate in words"] = () => With(Driver.OrderRateEnv, "two hundred"),
    };

    public static TheoryData<string> RefusedEnvironments() => [.. Refused.Keys];

    private sealed record Outcome(int Status, string Stdout, string Stderr);

    private static Outcome Run(IReadOnlyDictionary<string, string> env, Driver.Builder builder, string input = "")
    {
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var log = new DriverLog(stderr, new Masker(Masker.EnvSecrets(env)));
        int status = Driver.Run(env, new StringReader(input), stdout, log, builder);
        return new Outcome(status, stdout.ToString(), stderr.ToString());
    }

    [Theory]
    [MemberData(nameof(RefusedEnvironments))]
    public void WithoutTheNonceAndBothOptInsTheDriverExits2BeforeAnyClientIsBuilt(string name)
    {
        Dictionary<string, string> env = Refused[name]();
        int built = 0;

        Outcome outcome = Run(
            env,
            (_, _) =>
            {
                built++;
                throw new InvalidOperationException("no client may be built");
            },
            DriverTests.Line(1, "place_order", "{}"));

        Assert.Equal(Driver.Refused, outcome.Status);
        Assert.Equal(0, built);
        Assert.Empty(outcome.Stdout);
        Assert.Single(outcome.Stderr.TrimEnd('\n').Split('\n'));
        Assert.StartsWith("refusing to start: ", outcome.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Nonce, outcome.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void WithTheNonceAndBothOptInsTheClientIsBuiltOnceAndABuildFailureIsARefusal()
    {
        int built = 0;
        Dictionary<string, string> env = AllSet();
        env["TRADESMART_ACCESS_TOKEN"] = "synthetic-token-scan-0001";

        Outcome outcome = Run(
            env,
            (_, _) =>
            {
                built++;
                throw new InvalidOperationException("stop here: token synthetic-token-scan-0001");
            });

        Assert.Equal(1, built);
        Assert.Equal(Driver.Refused, outcome.Status);
        Assert.Empty(outcome.Stdout); // no handshake without a client
        Assert.StartsWith("could not build the client: InvalidOperationException: stop here", outcome.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-token-scan-0001", outcome.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void WithTheNonceAndBothOptInsTheBuiltClientIsServedAndClosed()
    {
        using var broker = new OfflineBroker();
        bool closed = false;

        Outcome outcome = Run(
            AllSet(),
            (_, _) =>
            {
                TradeSmart client = Driver.Tapped(broker.Client(new ClientConfig { MaxRetries = 0 }));
                return new Driver.Built(client, "uat", [], () =>
                {
                    closed = true;
                    client.Dispose();
                });
            },
            DriverTests.Line(1, "profile"));

        Assert.Equal(Driver.Ok, outcome.Status);
        string[] lines = outcome.Stdout.Split('\n');
        Assert.Equal(3, lines.Length); // the handshake, the reply, and the end of the last line
        Assert.Equal(Nonce, DriverTests.Obj(DriverTests.Obj(lines[0])["hello"])["run"]);
        Assert.True(closed);
        Assert.Equal("UserDetails", Assert.Single(broker.Requests).Endpoint);
    }

    // ------------------------------------------------------------------ the environment planning (no client built)

    [Fact]
    public void ANonProductionEnvironmentNeedsItsUrlsAndRefusesAShellToken()
    {
        using var environment = TestEnvironment.Create();
        var env = new Dictionary<string, string>(environment.Variables, StringComparer.Ordinal) { ["TRADESMART_ENV"] = "uat" };
        env.Remove("TRADESMART_TOKEN_FILE"); // the isolated environment points it at its own token.json

        Driver.Refusal missing = Assert.Throws<Driver.Refusal>(() => Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System));
        Assert.Contains("TRADESMART_ENV_BASE_URL", missing.Message, StringComparison.Ordinal);

        env["TRADESMART_ENV_BASE_URL"] = "https://uat.example.test/NorenWClientAPIv2";
        env["TRADESMART_ENV_WS_URL"] = "wss://uat.example.test/NorenWSAPI/";
        env["TRADESMART_ENV_AUTHORIZE_URL"] = "https://uat.example.test/authorize";
        Driver.EnvironmentPlan plan = Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System);
        Assert.Equal("uat", plan.Name);
        Assert.Equal("https://uat.example.test/NorenWClientAPIv2", plan.Config.BaseUrl);
        Assert.EndsWith("uat-token.json", plan.Environment.Get("TRADESMART_TOKEN_FILE"), StringComparison.Ordinal);

        env["TRADESMART_ACCESS_TOKEN"] = "synthetic-shell-token-0001";
        Driver.Refusal shell = Assert.Throws<Driver.Refusal>(() => Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System));
        Assert.Contains("TRADESMART_ACCESS_TOKEN is set in the shell", shell.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-shell-token-0001", shell.Message, StringComparison.Ordinal);

        env.Remove("TRADESMART_ACCESS_TOKEN");
        string folder = Path.GetDirectoryName(plan.Environment.Get("TRADESMART_TOKEN_FILE"))!;
        env["TRADESMART_TOKEN_FILE"] = Path.Combine(folder, "token.json");
        Assert.Contains(
            "is the production token file",
            Assert.Throws<Driver.Refusal>(() => Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System)).Message,
            StringComparison.Ordinal);

        env["TRADESMART_TOKEN_FILE"] = Path.Combine(environment.Root, "TOKEN.json");
        Assert.Contains(
            "named token.json",
            Assert.Throws<Driver.Refusal>(() => Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System)).Message,
            StringComparison.Ordinal);

        env["TRADESMART_ENV"] = "Bad Name";
        Assert.Contains(
            "not a valid environment name",
            Assert.Throws<Driver.Refusal>(() => Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionKeepsTheBaseUrlOverrideAndTheOrderRateComesFromTheHarnessOnly()
    {
        using var environment = TestEnvironment.Create();
        var env = new Dictionary<string, string>(environment.Variables, StringComparer.Ordinal)
        {
            ["TRADESMART_BASE_URL"] = "http://127.0.0.1:9/NorenWClientAPIv2",
            [Driver.OrderRateEnv] = "300",
        };

        Driver.EnvironmentPlan plan = Driver.PlanEnvironment(env, environment.Platform, environment.CurrentDirectory, TimeProvider.System);

        Assert.Equal("production", plan.Name);
        Assert.Equal("http://127.0.0.1:9/NorenWClientAPIv2", plan.Config.BaseUrl);
        Assert.Equal(300, plan.Config.OrderRateLimitPerMinute);
        Assert.Equal(ClientConfig.Default.OrderRateLimitPerSecond, plan.Config.OrderRateLimitPerSecond);
        Assert.Equal(ClientConfig.Default.ConnectTimeout, plan.Config.ConnectTimeout); // the harness's reply timeout assumes the defaults
        Assert.Equal(ClientConfig.Default.ReadTimeout, plan.Config.ReadTimeout);
        Assert.Equal(600, Driver.PlanEnvironment(
            environment.Variables, environment.Platform, environment.CurrentDirectory, TimeProvider.System).Config.OrderRateLimitPerMinute);
    }

    [Fact]
    public void TheRealBuilderWithFakeOptInsButNoLoginRefusesAndSendsNothing()
    {
        using var environment = TestEnvironment.Create();
        var env = new Dictionary<string, string>(environment.Variables, StringComparer.Ordinal)
        {
            [Driver.NonceEnv] = Nonce,
            ["TRADESMART_LIVE_TESTS"] = "1",
            ["TRADESMART_LIVE_ORDER_TESTS"] = "1",
            ["TRADESMART_CLIENT_ID"] = "TEST01",
            ["TRADESMART_BASE_URL"] = "http://127.0.0.1:9/NorenWClientAPIv2",
        };

        Outcome outcome = Run(env, Driver.BuildFromEnvironment, DriverTests.Line(1, "place_order", "{}"));

        Assert.Equal(Driver.Refused, outcome.Status);
        Assert.Empty(outcome.Stdout);
        Assert.StartsWith("could not build the client: ", outcome.Stderr, StringComparison.Ordinal);
        Assert.Contains("the driver never logs in", outcome.Stderr, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the built program, in a child process

    private static string? DotnetHost()
    {
        // The runtime folder is <dotnet root>/shared/Microsoft.NETCore.App/<version>/.
        string root = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        string host = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(host) ? host : null;
    }

    private static (int Exit, string Stdout, string Stderr) RunChild(IReadOnlyDictionary<string, string> env, string input)
    {
        string host = DotnetHost() ?? throw new InvalidOperationException("no dotnet host beside the runtime");
        string dll = Path.Combine(AppContext.BaseDirectory, "TradeSmart.LiveDriver.dll");
        Assert.True(File.Exists(dll), dll);
        var start = new ProcessStartInfo(host)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(dll);
        start.Environment.Clear();
        foreach ((string name, string value) in env)
        {
            start.Environment[name] = value;
        }

        // The .NET 11 image runs the net10.0 build by rolling forward (its Dockerfile sets this); keep it.
        if (Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD") is { } rollForward)
        {
            start.Environment["DOTNET_ROLL_FORWARD"] = rollForward;
        }

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        process.StandardInput.Write(input);
        process.StandardInput.Close();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(60)), "the driver did not exit");
        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    [Fact]
    public void TheBuiltProgramRefusesAnEmptyEnvironmentWithNothingOnStdout()
    {
        using var environment = TestEnvironment.Create();
        (int exit, string stdout, string stderr) = RunChild(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["HOME"] = environment.Root },
            DriverTests.Line(1, "place_order", "{}"));

        Assert.Equal(Driver.Refused, exit);
        Assert.Empty(stdout);
        Assert.StartsWith("refusing to start: " + Driver.NonceEnv, stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBuiltProgramWithFakeOptInsButNoLoginExits2AndWritesNothingOnStdout()
    {
        using var environment = TestEnvironment.Create();
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = environment.Root,
            ["XDG_CONFIG_HOME"] = Path.Combine(environment.Root, "config"),
            [Driver.NonceEnv] = Nonce,
            ["TRADESMART_LIVE_TESTS"] = "1",
            ["TRADESMART_LIVE_ORDER_TESTS"] = "1",
            ["TRADESMART_CLIENT_ID"] = "TEST01",
            ["TRADESMART_BASE_URL"] = "http://127.0.0.1:9/NorenWClientAPIv2",
        };

        // Isolated from a real saved login on Windows too (APPDATA, then USERPROFILE, then the OS profile): every
        // variable the token and keys paths read points into this test's own folder.
        foreach (string name in new[] { "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TRADESMART_TOKEN_FILE" })
        {
            env[name] = environment.Get(name) ?? throw new InvalidOperationException(name + " is not isolated");
        }

        (int exit, string stdout, string stderr) = RunChild(env, DriverTests.Line(1, "place_order", "{}"));

        Assert.Equal(Driver.Refused, exit);
        Assert.Empty(stdout);
        Assert.Contains("could not build the client", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Nonce, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("TEST01", stderr, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the source scan

    private static string Source(string file) => File.ReadAllText(Path.Combine(DriverFolder, file));

    /// <summary>The text of the member that starts at <paramref name="signature"/>, to its closing brace.</summary>
    private static string Body(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "not found: " + signature);
        int open = source.IndexOf('{', start);
        int depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            depth += source[i] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0)
            {
                return source[start..(i + 1)];
            }
        }

        throw new InvalidOperationException("unbalanced braces after " + signature);
    }

    private static IEnumerable<string> DriverFiles(string folder) =>
        LiveScanTests.Files(folder).Where(path => path.EndsWith(".cs", StringComparison.Ordinal)).Select(path => Path.Combine(folder, path));

    [Fact]
    public void ProgramOnlyLaunchesTheDriverWithTheProcessEnvironmentAndTheRealBuilder()
    {
        string program = Source("Program.cs");
        string main = Body(program, "static int Main(");
        Assert.Contains("Driver.Launch(", main, StringComparison.Ordinal);
        Assert.Contains("Driver.BuildFromEnvironment", main, StringComparison.Ordinal);
        Assert.DoesNotContain("TradeSmart(", main, StringComparison.Ordinal);
    }

    [Fact]
    public void RunChecksTheRefusalBeforeTheBuilderIsCalledAndServesOnlyAfterIt()
    {
        string run = Body(Source("Driver.cs"), "public static int Run(");
        int refusal = run.IndexOf("StartRefusal(", StringComparison.Ordinal);
        int build = run.IndexOf("builder(", StringComparison.Ordinal);
        Assert.True(refusal >= 0, "Run never checks the refusal");
        Assert.True(build > refusal, "the builder runs before the refusal check");
        Assert.True(run.IndexOf("Serve(", StringComparison.Ordinal) > build);
        Assert.Equal(1, Regex.Count(run, @"\bbuilder\(")); // built once, never again
    }

    [Fact]
    public void TheProtocolStreamIsTakenBeforeConsoleOutputIsRedirected()
    {
        string streams = Body(Source("Driver.cs"), "public static int OnProcessStreams(");
        int capture = streams.IndexOf("Console.OpenStandardOutput()", StringComparison.Ordinal);
        Assert.True(capture >= 0);
        Assert.True(streams.IndexOf("Console.SetOut(", StringComparison.Ordinal) > capture);
        Assert.True(streams.IndexOf("Console.SetError(", StringComparison.Ordinal) > capture);
        Assert.True(streams.IndexOf("body(", StringComparison.Ordinal) > streams.IndexOf("Console.SetOut(", StringComparison.Ordinal));
        string launch = Body(Source("Driver.cs"), "public static int Launch(");
        Assert.Contains("OnProcessStreams(", launch, StringComparison.Ordinal);
        Assert.Contains("Run(", launch, StringComparison.Ordinal);
    }

    [Fact]
    public void StandardOutputIsNamedOnlyWhereTheProtocolStreamIsTaken()
    {
        int named = 0;
        foreach (string file in DriverFiles(DriverFolder).Concat(DriverFiles(OfflineFolder)))
        {
            string text = File.ReadAllText(file);
            named += Regex.Count(text, @"Console\s*\.\s*OpenStandardOutput\b");
            Assert.DoesNotMatch(@"Console\s*\.\s*(Write|WriteLine|Out)\b", text);
        }

        Assert.Equal(1, named);
    }

    [Fact]
    public void EveryMethodOfTheCallTableMakesExactlyOneClientCall()
    {
        string source = Source("Driver.cs");
        int start = source.IndexOf("// ---- the call table", StringComparison.Ordinal);
        int end = source.IndexOf("// ---- end of the call table", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string table = source[start..end];
        MatchCollection entries = Regex.Matches(table, @"\b(Write|Read|Sliced)\(\s*""([a-z_]+)""");
        var names = new List<string>();
        for (int i = 0; i < entries.Count; i++)
        {
            int to = i + 1 < entries.Count ? entries[i + 1].Index : table.Length;
            string entry = table[entries[i].Index..to];
            Assert.True(1 == Regex.Count(entry, @"\bc\s*\.\s*[A-Za-z]+\s*\("), entries[i].Groups[2].Value + ": " + entry);
            names.Add(entries[i].Groups[2].Value);
        }

        Assert.Equal(Driver.Methods.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheDriverFilesNeverSleepRetryOrBatch()
    {
        foreach (string file in DriverFiles(DriverFolder).Concat(DriverFiles(OfflineFolder)))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotMatch(@"Thread\s*\.\s*Sleep|Task\s*\.\s*Delay|SpinWait", text);
            Assert.DoesNotMatch(@"(?i)\bretry\s*\(|\bretries\b\s*=", text);
            // The client's blocking methods only, one at a time.
            Assert.DoesNotMatch(@"Parallel\s*\.|Task\s*\.\s*WhenAll|\bc\s*\.\s*\w+Async\s*\(|\bclient\s*\.\s*\w+Async\s*\(", text);
        }
    }

    [Fact]
    public void TheOfflineDriverNeverReadsTheOptInsNorBuildsAClientFromTheEnvironment()
    {
        foreach (string file in DriverFiles(OfflineFolder))
        {
            string text = File.ReadAllText(file);
            foreach (string forbidden in new[]
                     {
                         "TRADESMART_LIVE_TESTS", "TRADESMART_LIVE_ORDER_TESTS", "FromEnv", "BuildFromEnvironment",
                         "Driver.Run(", "Driver.Launch(", "HandlerTransport",
                     })
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
            }
        }

        string program = File.ReadAllText(Path.Combine(OfflineFolder, "Program.cs"));
        Assert.Contains("new OfflineBroker(", program, StringComparison.Ordinal);
        Assert.Contains("Driver.Serve(", program, StringComparison.Ordinal);
    }

    [Fact]
    public void TheRealDriverNeverNamesTheOfflineBroker()
    {
        foreach (string file in DriverFiles(DriverFolder))
        {
            Assert.DoesNotContain("OfflineBroker", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }
}
