using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class VectorFilesTests
{
    [Fact]
    public void LoadReadsTheHeaderAndEveryCase()
    {
        VectorFile vectors = VectorFiles.Load("checksum.json");

        Assert.StartsWith("Authorisation checksum", vectors.Description, StringComparison.Ordinal);
        Assert.Equal("tradesmart.auth.compute_checksum", vectors.Source);
        Assert.NotEmpty(vectors.Cases);
        Assert.All(vectors.Cases, vectorCase =>
        {
            Assert.False(string.IsNullOrWhiteSpace(vectorCase.Name));
            Assert.IsType<OrderedMap>(vectorCase.Input);
        });
    }

    [Fact]
    public void LoadKeepsNumbersAsTheirExactText()
    {
        VectorCase vectorCase = VectorFiles.Load("time_conversion.json").Cases
            .Single(c => c.Name == "to_epoch_epoch_int_passes_through");

        var input = Assert.IsType<OrderedMap>(vectorCase.Input);
        var value = Assert.IsType<OrderedMap>(input["value"]);
        Assert.Equal(new JsonNumber("1794282300"), value["epoch"]);
    }

    [Fact]
    public void LoadKeepsALoneSurrogateEscapeForTheWriterVectors()
    {
        static IEnumerable<string> Strings(object? value) => value switch
        {
            string text => [text],
            OrderedMap map => map.Values.SelectMany(Strings),
            IReadOnlyList<object?> list => list.SelectMany(Strings),
            _ => [],
        };

        VectorFile vectors = VectorFiles.Load("jdata_encoding.json");

        string[] all = [.. vectors.Cases.SelectMany(c => Strings(c.Input))];
        Assert.Contains("a\ud800b", all);
        Assert.Contains("\udfff", all);
    }

    [Fact]
    public void LoadReadsTheTolerance()
    {
        Tolerance? floats = VectorFiles.Load("carry_forward.json").Tolerance;
        Tolerance? decimals = VectorFiles.Load("buildup.json").Tolerance;

        Assert.Equal(new Tolerance(1e-9, 1e-12, null), floats);
        Assert.Equal(new Tolerance(null, null, 0m), decimals);
    }

    public static TheoryData<string> AllVectorFiles() =>
        [.. Directory.EnumerateFiles(RepoPaths.Conformance, "*.json").Select(path => Path.GetFileName(path)).Order()];

    [Theory]
    [MemberData(nameof(AllVectorFiles))]
    public void LoadReadsEveryConformanceFile(string file)
    {
        VectorFile vectors = VectorFiles.Load(file);

        Assert.NotEmpty(vectors.Cases);
    }

    [Fact]
    public void LoadReadsADecimalToleranceWithAnExponent()
    {
        Tolerance? tolerance = VectorFiles.Load("pcr.json").Tolerance;

        Assert.NotNull(tolerance);
        Assert.Equal(1e-12m, tolerance.DecimalAbs);
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("1 000")]
    [InlineData("")]
    public void ReadToleranceRefusesADecimalWithSeparators(string text)
    {
        object? node = JsonReader.Parse("{\"decimal_abs\":\"" + text + "\"}");

        Assert.Throws<FormatException>(() => VectorFiles.ReadTolerance(node));
    }

    [Fact]
    public void LoadRefusesAMissingFile()
    {
        Assert.Throws<FileNotFoundException>(() => VectorFiles.Load("no_such_file.json"));
    }
}
