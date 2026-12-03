using System.Text;
using TradeSmartOnline.Sdk.Core.Instruments;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>script_master_parse.json</c> (contract §8.3): the delimiter, the CSV rules, trimming, short and long
/// rows, duplicate headers, the byte-order mark, and a file that is not UTF-8 or holds a NUL, through the parser of a
/// stream and of a saved file.
/// </summary>
public sealed class ScriptMasterParseVectorsTests
{
    private const string File = "script_master_parse.json";

    public static TheoryData<string> CaseNames() => [.. VectorFiles.Load(File).Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatchesFromAStream(string name)
    {
        (byte[] bytes, OrderedMap expected) = Case(name);

        Check(expected, () => Parser.Parse(new MemoryStream(bytes), "NSE_symbols.txt"));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CaseMatchesFromAFile(string name)
    {
        (byte[] bytes, OrderedMap expected) = Case(name);
        using var environment = TestEnvironment.Create();
        string path = Path.Combine(environment.Root, "NSE_symbols.txt");
        System.IO.File.WriteAllBytes(path, bytes);

        Check(expected, () => Parser.Load(path));
    }

    private static (byte[] Bytes, OrderedMap Expected) Case(string name)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        byte[] bytes = input.TryGetValue("bytes_hex", out object? hex)
            ? Convert.FromHexString((string)hex!)
            : Encoding.UTF8.GetBytes((string)input["text"]!);
        return (bytes, (OrderedMap)vector.Expected!);
    }

    private static void Check(OrderedMap expected, Func<IReadOnlyList<IReadOnlyDictionary<string, string>>> parse)
    {
        if (expected.TryGetValue("error", out object? error))
        {
            Assert.Equal("ResponseParseError", error);
            ResponseParseException thrown = Assert.Throws<ResponseParseException>(() => parse());
            Assert.Equal(200, thrown.HttpStatus);
            Assert.Equal("", thrown.Body);
            Assert.Equal("script_master", thrown.Endpoint);
            Assert.Contains("NSE_symbols.txt", thrown.Message, StringComparison.Ordinal);
            Assert.EndsWith("delete it and download the instruments again", thrown.Message, StringComparison.Ordinal);
            return;
        }

        var rows = (IReadOnlyList<object?>)expected["rows"]!;
        IReadOnlyList<IReadOnlyDictionary<string, string>> actual = parse();
        Assert.Equal(rows.Count, actual.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var want = (OrderedMap)rows[i]!;
            IReadOnlyDictionary<string, string> got = actual[i];
            Assert.Equal(
                want.Keys.Order(StringComparer.Ordinal).ToArray(),
                got.Keys.Order(StringComparer.Ordinal).ToArray());
            foreach (string key in want.Keys)
            {
                Assert.Equal((string)want[key]!, got[key]);
            }

            // The vector's keys are sorted; the enumeration (header order) must hold the same pairs.
            Assert.Equal(want.Count, got.Count);
            Assert.Equal(
                want.Keys.Order(StringComparer.Ordinal).Select(k => k + "=" + (string)want[k]!),
                got.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));
        }
    }
}
