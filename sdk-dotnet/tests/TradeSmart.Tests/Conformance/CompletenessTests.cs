using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Conformance completeness (conformance README "Inexpressible cases"): every vector file has a
/// <c>&lt;PascalName&gt;VectorsTests</c> class, Required and Recommended files alike (a file without one fails);
/// every case of every file is given to a theory of its class (so it runs, or is skipped through
/// <see cref="Skips.Skip"/>, which refuses an unlisted case, while <see cref="Skips.Ran"/> refuses a listed one); and
/// every listed name still exists.
/// </summary>
/// <remarks>
/// "Given to a theory" is read from the classes' own <c>[MemberData]</c> sources by reflection: xUnit v3 has no
/// in-process launcher a test can drive (Java re-runs the classes through the JUnit launcher instead). Each theory
/// argument row starts with the case name.
/// </remarks>
public sealed partial class CompletenessTests
{
    private static string ContractPath => Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "sdk-behaviour.md");

    private static IReadOnlyList<string> Files() =>
        [.. Directory.GetFiles(RepoPaths.Conformance, "*.json").Select(Path.GetFileName).Cast<string>()
            .Order(StringComparer.Ordinal)];

    /// <summary><c>read_payloads.json</c> to <c>ReadPayloadsVectorsTests</c>.</summary>
    private static string ClassName(string file) =>
        string.Concat(file[..^".json".Length].Split('_').Select(part => char.ToUpperInvariant(part[0]) + part[1..]))
        + "VectorsTests";

    private static Type? TestClass(string file) =>
        typeof(CompletenessTests).Assembly.GetType(typeof(CompletenessTests).Namespace + "." + ClassName(file));

    /// <summary>The contract's §1 vector table: file to level (<c>Required</c> / <c>Recommended</c>).</summary>
    private static Dictionary<string, string> Levels()
    {
        var levels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(ContractPath))
        {
            Match row = TableRow().Match(line);
            if (row.Success)
            {
                levels[row.Groups["file"].Value] = row.Groups["level"].Value;
            }
        }

        return levels;
    }

    [GeneratedRegex(@"^\|\s*`(?<file>[a-z_]+\.json)`\s*\|\s*(?<level>[A-Za-z]+)\s*\|")]
    private static partial Regex TableRow();

    /// <summary>Every case name of <paramref name="file"/>: the <c>name</c> of each object in any top-level list.</summary>
    private static List<string> CaseNames(string file)
    {
        var root = (OrderedMap)JsonReader.Parse(File.ReadAllBytes(Path.Combine(RepoPaths.Conformance, file)), keepLoneSurrogates: true)!;
        var names = new List<string>();
        foreach (KeyValuePair<string, object?> section in root)
        {
            if (section.Value is IReadOnlyList<object?> items)
            {
                names.AddRange(items.OfType<OrderedMap>().Select(item => item["name"]).OfType<string>());
            }
        }

        return names;
    }

    /// <summary>The first argument of every row of every <c>[MemberData]</c> source of <paramref name="type"/>'s theories.</summary>
    private static HashSet<string> TheoryCaseNames(Type type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
        {
            foreach (MemberDataAttribute data in method.GetCustomAttributes<MemberDataAttribute>())
            {
                Type source = data.MemberType ?? type;
                const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;
                object? rows = source.GetMethod(data.MemberName, Flags) is { } member
                    ? member.Invoke(null, data.Arguments)
                    : source.GetProperty(data.MemberName, Flags)?.GetValue(null)
                        ?? source.GetField(data.MemberName, Flags)?.GetValue(null);
                Assert.NotNull(rows);
                foreach (object? row in (IEnumerable)rows)
                {
                    object?[] values = row switch
                    {
                        ITheoryDataRow theoryRow => theoryRow.GetData(),
                        object?[] array => array,
                        _ => [row],
                    };
                    if (values.Length > 0 && values[0] is string name)
                    {
                        names.Add(name);
                    }
                }
            }
        }

        return names;
    }

    [Fact]
    public void EveryVectorFileHasATestClass()
    {
        List<string> missing = [.. Files()
            .Where(file => TestClass(file) is null)
            .Select(file => file + " (expected " + ClassName(file) + ")")];

        Assert.Empty(missing);
    }

    [Fact]
    public void TheContractTableListsEveryVectorFileAndEveryRequiredFileRuns()
    {
        Dictionary<string, string> levels = Levels();

        Assert.Equal("Required", levels.GetValueOrDefault("oco_requests.json"));
        Assert.Equal("Required", levels.GetValueOrDefault("chain_window.json"));
        Assert.Contains("Recommended", levels.Values);
        Assert.Equal(Files(), levels.Keys.Order(StringComparer.Ordinal));
        Assert.All(
            levels.Where(level => level.Value == "Required"),
            level => Assert.True(TestClass(level.Key) is not null, level.Key + " is Required and has no test class"));
    }

    [Fact]
    public void EverySkipNamesAnExistingCaseWithAReason()
    {
        var stale = new List<string>();
        foreach ((string key, string reason) in Skips.List)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), key);
            int colon = key.IndexOf(':', StringComparison.Ordinal);
            Assert.True(colon > 0, key + " is not <file>:<case>");
            string file = key[..colon];
            if (!Files().Contains(file) || !CaseNames(file).Contains(key[(colon + 1)..]))
            {
                stale.Add(key);
            }
        }

        Assert.Empty(stale);
        Assert.Equal(17, Skips.List.Count);
    }

    [Fact]
    public void EveryCaseIsGivenToATheoryOfItsClass()
    {
        var problems = new List<string>();
        int cases = 0;
        foreach (string file in Files())
        {
            Type? type = TestClass(file);
            if (type is null)
            {
                continue;
            }

            HashSet<string> given = TheoryCaseNames(type);
            foreach (string name in CaseNames(file))
            {
                cases++;
                if (!given.Contains(name))
                {
                    problems.Add(file + ":" + name + " is not given to any theory of " + type.Name);
                }
            }
        }

        Assert.Empty(problems);
        Assert.True(cases > 1000, cases + " cases");
    }

    /// <summary>
    /// The vector files whose classes may skip: each maps its arguments through a reader that throws
    /// <see cref="InexpressibleArgumentException"/> for a value C# cannot take, and skips only on that exception.
    /// </summary>
    private static readonly string[] FilesWithSkips =
        ["oco_requests.json", "order_validation.json", "read_payloads.json", "slice_plan.json"];

    private static string SourceFolder => Path.Combine(RepoPaths.SdkRoot, "tests", "TradeSmart.Tests", "Conformance");

    private static IEnumerable<Type> VectorClasses() => Files().Select(TestClass).OfType<Type>();

    [Fact]
    public void OnlyThePinnedFilesHaveSkips() =>
        Assert.Equal(
            FilesWithSkips,
            Skips.List.Keys.Select(key => key[..key.IndexOf(':', StringComparison.Ordinal)]).Distinct().Order(StringComparer.Ordinal));

    [Fact]
    public void AClassSkipsOnlyOnAnInexpressibleArgumentAndMarksEveryOtherCaseRun()
    {
        foreach (string file in FilesWithSkips)
        {
            string source = File.ReadAllText(Path.Combine(SourceFolder, ClassName(file) + ".cs"));
            Assert.Contains("if (error is InexpressibleArgumentException)", source, StringComparison.Ordinal);
            Assert.Contains("Skips.Skip(FileName, name);", source, StringComparison.Ordinal);
            Assert.Contains("Skips.Ran(FileName, name);", source, StringComparison.Ordinal);
            Assert.Equal(1, Count(source, "Skips.Skip("));
        }
    }

    [Fact]
    public void NoVectorClassSkipsAnyOtherWay()
    {
        string[] forbidden = ["Assert.Skip", "Skip =", "SkipWhen", "SkipUnless", "Explicit =", "Skips.IsListed"];
        foreach (string path in Directory.GetFiles(SourceFolder, "*VectorsTests.cs"))
        {
            string source = File.ReadAllText(path);
            string file = Path.GetFileName(path);
            Assert.All(forbidden, word => Assert.True(
                !source.Contains(word, StringComparison.Ordinal), file + " skips through " + word));
            if (!FilesWithSkips.Any(f => ClassName(f) + ".cs" == file))
            {
                Assert.True(!source.Contains("Skips.Skip(", StringComparison.Ordinal), file + " skips but is not pinned");
            }
        }
    }

    [Fact]
    public void NoVectorTestIsMarkedSkippedOrExplicit()
    {
        foreach (Type type in VectorClasses())
        {
            foreach (MethodInfo method in type.GetMethods())
            {
                foreach (FactAttribute fact in method.GetCustomAttributes<FactAttribute>())
                {
                    string where = type.Name + "." + method.Name;
                    Assert.True(fact.Skip is null, where + " has Skip");
                    Assert.True(fact.SkipWhen is null && fact.SkipUnless is null, where + " has SkipWhen/SkipUnless");
                    Assert.False(fact.Explicit, where + " is Explicit");
                }
            }
        }
    }

    private static int Count(string text, string word)
    {
        int count = 0;
        for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    [Fact]
    public void EveryListedSkipBelongsToAFileWithATestClass() =>
        Assert.All(Skips.List.Keys, key => Assert.NotNull(TestClass(key[..key.IndexOf(':', StringComparison.Ordinal)])));
}
