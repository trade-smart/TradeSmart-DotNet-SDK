using System.Globalization;
using TradeSmartOnline.Sdk.Core.Json;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// The allowed difference between an SDK result and a vector's expected value. An empty <c>tolerance</c> object
/// (<c>{}</c>) reads as a tolerance with every bound <see langword="null"/>, and a reader that takes a missing bound as 0
/// treats it like no <c>tolerance</c> at all (exact): those readers cannot tell the two apart, and no vector file needs
/// them to.
/// </summary>
internal sealed record Tolerance(double? Abs, double? Rel, decimal? DecimalAbs);

/// <summary>
/// One case of a vector file. <c>Input</c> and <c>Expected</c> are the values of the SDK's own JSON reader
/// (<see cref="JsonReader"/>): <see cref="OrderedMap"/>, read-only lists, <see cref="JsonNumber"/> (the exact
/// number text), strings, booleans and <see langword="null"/>.
/// </summary>
internal sealed record VectorCase(string Name, object? Input, object? Expected);

/// <summary>One file of <c>specifications/conformance</c>; <c>Source</c> is absent in a few files.</summary>
internal sealed record VectorFile(
    string Description, string? Source, Tolerance? Tolerance, IReadOnlyList<VectorCase> Cases);

/// <summary>Loads the shared conformance vectors.</summary>
internal static class VectorFiles
{
    /// <summary>Loads <paramref name="file"/> (for example <c>checksum.json</c>) from the conformance folder.</summary>
    public static VectorFile Load(string file)
    {
        string path = Path.Combine(RepoPaths.Conformance, file);
        OrderedMap root = JsonReader.Parse(File.ReadAllBytes(path), keepLoneSurrogates: true) as OrderedMap
            ?? throw new InvalidDataException($"{file}: not a JSON object");

        if (Required(root, "cases", file) is not IReadOnlyList<object?> items)
        {
            throw new InvalidDataException($"{file}: \"cases\" is not a list");
        }

        VectorCase[] cases = [.. items.Select(item =>
        {
            OrderedMap entry = item as OrderedMap ?? throw new InvalidDataException($"{file}: a case is not an object");
            return new VectorCase(
                Text(Required(entry, "name", file), "name", file),
                entry.TryGetValue("input", out object? input) ? input : null,
                entry.TryGetValue("expected", out object? expected) ? expected : null);
        })];

        return new VectorFile(
            Text(Required(root, "description", file), "description", file),
            root.TryGetValue("source", out object? source) && source is not null ? Text(source, "source", file) : null,
            ReadTolerance(root.TryGetValue("tolerance", out object? tolerance) ? tolerance : null),
            cases);
    }

    /// <summary>
    /// The raw case objects of one list-valued section of <paramref name="file"/>, for files whose cases carry their
    /// fields at the top level instead of in <c>input</c> / <c>expected</c> (<c>chain_window.json</c>'s <c>cases</c>
    /// and <c>recenter_cases</c>, <c>chain_holders.json</c>'s <c>cases</c>). Each case has a <c>name</c>.
    /// </summary>
    public static IReadOnlyList<OrderedMap> LoadSection(string file, string section)
    {
        string path = Path.Combine(RepoPaths.Conformance, file);
        OrderedMap root = JsonReader.Parse(File.ReadAllBytes(path), keepLoneSurrogates: true) as OrderedMap
            ?? throw new InvalidDataException($"{file}: not a JSON object");
        if (Required(root, section, file) is not IReadOnlyList<object?> items)
        {
            throw new InvalidDataException($"{file}: \"{section}\" is not a list");
        }

        return [.. items.Select(item =>
        {
            OrderedMap entry = item as OrderedMap ?? throw new InvalidDataException($"{file}: a case is not an object");
            _ = Text(Required(entry, "name", file), "name", file);
            return entry;
        })];
    }

    private static object Required(OrderedMap node, string name, string file) =>
        node.TryGetValue(name, out object? value) && value is not null
            ? value
            : throw new InvalidDataException($"{file}: missing \"{name}\"");

    private static string Text(object value, string name, string file) =>
        value as string ?? throw new InvalidDataException($"{file}: \"{name}\" is not a string");

    /// <summary>Reads a file's <c>tolerance</c> object; <see langword="null"/> when absent.</summary>
    public static Tolerance? ReadTolerance(object? node)
    {
        if (node is not OrderedMap tolerance)
        {
            return null;
        }

        return new Tolerance(
            Number(tolerance, "abs"),
            Number(tolerance, "rel"),
            tolerance.TryGetValue("decimal_abs", out object? text) && text is not null
                ? decimal.Parse((string)text, NumberStyles.Float, CultureInfo.InvariantCulture)
                : null);
    }

    // Tolerances are test-side comparison bounds only, so binary floating point is fine here.
    private static double? Number(OrderedMap tolerance, string name) =>
        tolerance.TryGetValue(name, out object? value) && value is JsonNumber number
            ? double.Parse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture)
            : null;
}
