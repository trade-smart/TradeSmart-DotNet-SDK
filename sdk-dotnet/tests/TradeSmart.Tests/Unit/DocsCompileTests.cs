using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The documentation matches the real API: every fenced <c>csharp</c> block of <c>README.md</c> and <c>docs/*.md</c>
/// compiles with Roslyn against the built <c>TradeSmart.dll</c>, as a program of its own (top-level statements, the
/// guide's usings, and <c>client</c> / <c>stream</c> / <c>cancellationToken</c> in scope as the guide's introduction
/// says). A block preceded by <c>&lt;!-- no-compile --&gt;</c> is skipped (a WinForms or WPF form, a third-party logging
/// library), and the number of skipped blocks is pinned. Links in the README are absolute (it is the NuGet page), the
/// guide's own links resolve, and every example is a project of the solution, so the build compiles it.
/// </summary>
public sealed partial class DocsCompileTests
{
    /// <summary>The <c>&lt;!-- no-compile --&gt;</c> blocks: raise or lower it only with the documentation change.</summary>
    private const int ExpectedSkippedBlocks = 4;

    /// <summary>The usings every block compiles with (listed in <c>docs/README.md</c>).</summary>
    internal const string GuideUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.Extensions.Logging;
        global using TradeSmartOnline.Sdk;
        global using TradeSmartOnline.Sdk.Enums;
        global using TradeSmartOnline.Sdk.Errors;
        global using TradeSmartOnline.Sdk.Models;
        global using TradeSmartOnline.Sdk.Params;
        global using TradeSmartOnline.Sdk.Streaming;
        global using static DocContext;
        """;

    /// <summary>The names a short block may use without declaring them (a block's own local of the same name wins).</summary>
    private const string Context = """
        #pragma warning disable
        public static class DocContext
        {
            public static TradeSmart client = null!;
            public static TradeSmartStream stream = null!;
            public static CancellationToken cancellationToken;
        }
        """;

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(LoadReferences);

    [GeneratedRegex(@"^\s*```csharp\s*$")]
    private static partial Regex CSharpFence();

    [GeneratedRegex(@"^\s*```")]
    private static partial Regex AnyFence();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    /// <summary>A fenced <c>csharp</c> block: its page, the line of its opening fence, its code, and whether it is skipped.</summary>
    internal sealed record Block(string Page, int Line, string Code, bool Skipped);

    [Fact]
    public void TheGuideHasEveryPage()
    {
        string[] expected =
        [
            "README.md", "analytics.md", "architecture.md", "configuration.md", "deviations.md", "errors.md",
            "getting-started.md", "greeks.md", "instruments.md", "logging.md", "login.md", "orders.md", "reference.md", "sandbox.md",
            "streaming.md", "testing.md", "threads-and-cancellation.md",
        ];
        Assert.Equal(expected, GuidePages().Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryCSharpBlockCompiles()
    {
        Block[] blocks = [.. Blocks().Where(b => !b.Skipped)];
        Assert.True(blocks.Length >= 50, "compiled blocks: " + blocks.Length);
        ConcurrentBag<string> problems = [];
        Parallel.ForEach(blocks, block =>
        {
            foreach (string error in Compile(block.Code))
            {
                problems.Add($"{block.Page}:{block.Line}: {error}");
            }
        });
        Assert.Empty(problems.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheSkippedBlocksArePinned()
    {
        Block[] skipped = [.. Blocks().Where(b => b.Skipped)];
        Assert.True(
            skipped.Length == ExpectedSkippedBlocks,
            "skipped blocks: " + string.Join(", ", skipped.Select(b => $"{b.Page}:{b.Line}")));
    }

    /// <summary>The compile check itself catches a wrong name and a wrong argument type.</summary>
    [Fact]
    public void TheCompileCheckCatchesAMistake()
    {
        Assert.Empty(Compile("""Console.WriteLine(client.Profile().UserId);"""));
        Assert.NotEmpty(Compile("""Console.WriteLine(client.Profil().UserId);"""));
        Assert.NotEmpty(Compile("""client.Quote("NSE", 26000);"""));
        Assert.Empty(Compile("""public sealed class OnlyAType { }"""));
    }

    [Fact]
    public void TheReadmeLinksAreAbsolute()
    {
        string text = File.ReadAllText(Path.Combine(RepoPaths.SdkRoot, "README.md"));
        string[] relative = [.. MarkdownLink().Matches(text).Select(m => m.Groups[1].Value)
            .Where(target => !target.StartsWith("https://", StringComparison.Ordinal)
                && !target.StartsWith("mailto:", StringComparison.Ordinal))];
        Assert.Empty(relative);
    }

    [Fact]
    public void TheGuideLinksResolve()
    {
        List<string> broken = [];
        foreach (string page in GuidePages())
        {
            foreach (Match link in MarkdownLink().Matches(File.ReadAllText(page)))
            {
                string target = link.Groups[1].Value;
                if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith('#')
                    || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    continue;
                }

                string file = target.Split('#')[0];
                string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, file));
                if (!File.Exists(full) && !Directory.Exists(full))
                {
                    broken.Add(Path.GetFileName(page) + " -> " + target);
                }
            }
        }

        Assert.Empty(broken);
    }

    /// <summary>
    /// Every example is a project of the solution (so the build compiles it): a program with a <c>Program.cs</c>, or an
    /// xUnit test project (<c>OfflineBroker</c>) with its tests in <c>*Tests.cs</c>.
    /// </summary>
    [Fact]
    public void EveryExampleIsAProjectOfTheSolution()
    {
        string examples = Path.Combine(RepoPaths.SdkRoot, "examples");
        string[] names = [.. Directory.EnumerateDirectories(examples).Select(Path.GetFileName).OfType<string>()
            .Order(StringComparer.Ordinal)];
        Assert.True(names.Length >= 12, "examples: " + names.Length);
        Assert.Contains("Greeks", names);
        Assert.Contains("Analytics", names);
        Assert.Contains("OfflineBroker", names);
        string[] inSolution = [.. XDocument.Load(Path.Combine(RepoPaths.SdkRoot, "TradeSmart.slnx"))
            .Descendants("Project").Select(p => (string)p.Attribute("Path")!)];
        foreach (string name in names)
        {
            string folder = Path.Combine(examples, name);
            string project = Path.Combine(folder, name + ".csproj");
            Assert.True(File.Exists(project), name + ": no " + name + ".csproj");
            bool tests = File.ReadAllText(project).Contains("\"xunit.v3\"", StringComparison.Ordinal);
            Assert.True(
                tests ? Directory.EnumerateFiles(folder, "*Tests.cs").Any() : File.Exists(Path.Combine(folder, "Program.cs")),
                name + (tests ? ": a test project without *Tests.cs" : ": no Program.cs"));
            Assert.Contains($"examples/{name}/{name}.csproj", inSolution);
        }
    }

    /// <summary>
    /// The offline-broker example's tests run in this suite: its test files are compiled into this project (so the
    /// solution's single coverage report stays this suite's), and the example project is built but not run a second
    /// time by the solution's <c>dotnet test</c>.
    /// </summary>
    [Fact]
    public void TheOfflineBrokerExampleRunsInThisSuite()
    {
        string folder = Path.Combine(RepoPaths.SdkRoot, "examples", "OfflineBroker");
        var example = XDocument.Load(Path.Combine(folder, "OfflineBroker.csproj"));
        Assert.Equal(["false"], example.Descendants("IsTestProject").Select(e => e.Value.Trim()));
        Assert.Equal(["false"], example.Descendants("IsTestingPlatformApplication").Select(e => e.Value.Trim()));
        var suite = XDocument.Load(Path.Combine(RepoPaths.SdkRoot, "tests", "TradeSmart.Tests", "TradeSmart.Tests.csproj"));
        Assert.Contains(
            "../../examples/OfflineBroker/*Tests.cs",
            suite.Descendants("Compile").Select(e => (string?)e.Attribute("Include")));
        string[] classes = [.. Directory.EnumerateFiles(folder, "*Tests.cs").Select(Path.GetFileNameWithoutExtension).OfType<string>()];
        Assert.NotEmpty(classes);
        foreach (string name in classes)
        {
            Type? type = typeof(DocsCompileTests).Assembly.GetTypes().SingleOrDefault(t => t.Name == name);
            Assert.True(type is not null, name + " is not compiled into the suite");
            Assert.Contains(type!.GetMethods(), m => m.GetCustomAttributes(typeof(FactAttribute), true).Length > 0);
        }
    }

    /// <summary>The Greeks, analytics, login and testing pages each carry compiled C# (the login page its <c>FromEnv</c> use).</summary>
    [Theory]
    [InlineData("docs/greeks.md", 3)]
    [InlineData("docs/analytics.md", 5)]
    [InlineData("docs/login.md", 1)]
    [InlineData("docs/testing.md", 6)]
    [InlineData("docs/sandbox.md", 1)]
    public void EachNewFeaturePageHasCompiledBlocks(string page, int atLeast)
    {
        int compiled = Blocks().Count(b => b.Page == page && !b.Skipped);
        Assert.True(compiled >= atLeast, page + ": " + compiled + " compiled blocks");
    }

    /// <summary>
    /// An example that places an order says it is for a test account, is a dry run without <c>--place</c>, and never
    /// sends a <c>MARKET</c> order.
    /// </summary>
    [Fact]
    public void EveryOrderExampleIsMarkedForATestAccount()
    {
        string[] writes = ["PlaceOrder", "PlaceSlicedOrder", "PlaceGtt", "PlaceOco"];
        int found = 0;
        foreach (string program in Directory.EnumerateFiles(
            Path.Combine(RepoPaths.SdkRoot, "examples"), "Program.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(program);
            if (!writes.Any(w => text.Contains(w, StringComparison.Ordinal)))
            {
                continue;
            }

            found++;
            string name = Path.GetFileName(Path.GetDirectoryName(program))!;
            Assert.True(text.Contains("test account", StringComparison.OrdinalIgnoreCase), name + ": not marked for a test account");
            Assert.True(text.Contains("\"--place\"", StringComparison.Ordinal), name + ": not a dry run without --place");
            Assert.False(text.Contains("OrderType.MARKET", StringComparison.Ordinal), name + ": sends a MARKET order");
            Assert.True(text.Contains("Tag =", StringComparison.Ordinal), name + ": the order carries no tag");
            Assert.True(text.Contains("TRADESMART_ENVIRONMENT=sandbox", StringComparison.Ordinal), name + ": no word on the sandbox");
            Assert.True(text.Contains("docs/sandbox.md", StringComparison.Ordinal), name + ": does not link the sandbox guide");
            int shown = text.IndexOf("Environment: {client.Environment}", StringComparison.Ordinal);
            Assert.True(shown >= 0, name + ": does not print the environment");
            Assert.True(shown < text.IndexOf("client.Place", StringComparison.Ordinal), name + ": prints the environment after placing");
        }

        Assert.True(found >= 4, "order examples: " + found);
    }

    /// <summary>Every fenced <c>csharp</c> block of the README and the guide.</summary>
    internal static IReadOnlyList<Block> Blocks()
    {
        List<Block> blocks = [];
        foreach (string page in (string[])["README.md", .. GuidePages()])
        {
            string full = Path.IsPathRooted(page) ? page : Path.Combine(RepoPaths.SdkRoot, page);
            string[] lines = File.ReadAllLines(full);
            string? previous = null;
            for (int i = 0; i < lines.Length; i++)
            {
                if (CSharpFence().IsMatch(lines[i]))
                {
                    int start = i;
                    List<string> code = [];
                    for (i++; i < lines.Length && !AnyFence().IsMatch(lines[i]); i++)
                    {
                        code.Add(lines[i]);
                    }

                    bool skipped = previous?.Trim() == "<!-- no-compile -->";
                    blocks.Add(new Block(PublicText.Relative(full), start + 1, string.Join('\n', code), skipped));
                    previous = null;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(lines[i]))
                {
                    previous = lines[i];
                }
            }
        }

        return blocks;
    }

    /// <summary>The compile errors of <paramref name="code"/> as a program of its own (none when it compiles).</summary>
    internal static IReadOnlyList<string> Compile(string code)
    {
        CSharpParseOptions parse = new(LanguageVersion.Latest);
        SyntaxTree block = CSharpSyntaxTree.ParseText(code, parse, path: "block.cs");
        List<SyntaxTree> trees =
        [
            CSharpSyntaxTree.ParseText(GuideUsings, parse, path: "usings.cs"),
            CSharpSyntaxTree.ParseText(Context, parse, path: "context.cs"),
            block,
        ];
        bool hasStatements = block.GetRoot().ChildNodes().OfType<GlobalStatementSyntax>().Any();
        if (!hasStatements)
        {
            // A block that only declares types still needs an entry point to be a program.
            trees.Add(CSharpSyntaxTree.ParseText("return;", parse, path: "entry.cs"));
        }

        var compilation = CSharpCompilation.Create(
            "DocBlock",
            trees,
            References.Value,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        return [.. compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Id} line {d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")];
    }

    private static string[] GuidePages() =>
        [.. Directory.EnumerateFiles(Path.Combine(RepoPaths.SdkRoot, "docs"), "*.md").Order(StringComparer.Ordinal)];

    private static IReadOnlyList<MetadataReference> LoadReferences()
    {
        string trusted = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        Dictionary<string, string> byName = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            byName.TryAdd(Path.GetFileName(path), path);
        }

        byName["TradeSmart.dll"] = typeof(TradeSmart).Assembly.Location;
        return [.. byName.Values.Select(path => MetadataReference.CreateFromFile(path))];
    }
}
