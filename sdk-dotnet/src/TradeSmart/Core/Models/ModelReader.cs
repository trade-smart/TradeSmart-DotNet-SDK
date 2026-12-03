using System.Collections.Frozen;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Models;

/// <summary>How a model field treats a missing key or a value that fails its type (<c>models.json</c> flags).</summary>
[Flags]
internal enum FieldRules
{
    /// <summary>Optional, nullable, strict.</summary>
    None = 0,

    /// <summary>A missing key fails the record.</summary>
    Required = 1,

    /// <summary>A failing value is <see langword="null"/> (top-level records only), reported once per record.</summary>
    Lenient = 2,

    /// <summary>A failing value always fails the record (identity keys).</summary>
    Protected = 4,
}

/// <summary>
/// Reads one wire record for a generated parser (contract §7.1-7.2): each field read applies the field type, the
/// required, lenient and protected rules, nested models and lists, and remembers failures; <see cref="Finish{T}"/>
/// then fails the record or reports its nulled lenient fields. Leniency applies to a top-level record only: a nested
/// record (a model field or a list item) whose field fails fails as a whole, so its owner's field is nulled (lenient
/// owner) or fails.
/// </summary>
internal sealed class ModelReader
{
    private readonly string _model;
    private readonly IReadOnlyDictionary<string, object?> _wire;
    private readonly ParseContext _context;
    private readonly bool _nested;
    private SortedSet<string>? _failed;
    private SortedSet<string>? _nulled;
    private bool _protectedFailed;

    private ModelReader(string model, IReadOnlyDictionary<string, object?> wire, ParseContext context, bool nested)
    {
        _model = model;
        _wire = wire;
        _context = context;
        _nested = nested;
    }

    /// <summary>Starts reading <paramref name="wire"/> as <paramref name="model"/>.</summary>
    /// <exception cref="ModelParseException"><paramref name="wire"/> is not a JSON object.</exception>
    public static ModelReader Open(string model, object? wire, ParseContext context, bool nested)
    {
        ArgumentNullException.ThrowIfNull(context);
        return wire is IReadOnlyDictionary<string, object?> map
            ? new ModelReader(model, map, context, nested)
            : throw new ModelParseException(model, context.Subject(model), [], protectedKey: false);
    }

    /// <summary>A <c>Price</c> field.</summary>
    public decimal? Price(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, FieldTypes.Price, null);

    /// <summary>A <c>StreamPrice</c> field.</summary>
    public decimal? StreamPrice(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, FieldTypes.StreamPrice, null);

    /// <summary>A <c>Volume</c> field.</summary>
    public decimal? Volume(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, FieldTypes.Volume, null);

    /// <summary>A <c>Quantity</c> field.</summary>
    public long? Quantity(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, FieldTypes.Quantity, null);

    /// <summary>An <c>EpochTime</c> field.</summary>
    public DateTimeOffset? EpochTime(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, FieldTypes.EpochTime, null);

    /// <summary>An <c>ISTDateTime</c> field (an unknown shape is reported through the context, never the value).</summary>
    public DateTimeOffset? IstDateTime(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, value => FieldTypes.IstDateTime(value, _context.Shapes, _context.OnUnknownShape), null);

    /// <summary>A nullable <c>str</c> field (a JSON number keeps its exact text).</summary>
    public string? Str(string key, FieldRules rules, string? alias = null) =>
        Read(key, rules, alias, FieldTypes.Str, null);

    /// <summary>
    /// A non-nullable <c>str</c> field: <paramref name="fallback"/> when the key is absent; a present
    /// <see langword="null"/> or a failing value fails the record.
    /// </summary>
    public string Text(string key, FieldRules rules, string fallback, string? alias = null)
    {
        if (!Present(key, alias, rules, out string at, out object? value))
        {
            return fallback;
        }

        string? text;
        try
        {
            text = FieldTypes.Str(value);
        }
        catch (FieldParseException)
        {
            text = null;
        }

        if (text is null)
        {
            Fail(at, [at], rules, nullable: false);
            return fallback;
        }

        return text;
    }

    /// <summary>An <c>enum X</c> field: blank is <see langword="null"/>, a number is its text, an unknown value is kept.</summary>
    public T? Enum<T>(string key, FieldRules rules, Func<string, T> of, string? alias = null)
        where T : struct =>
        Read<T?>(key, rules, alias, value =>
        {
            string? text = FieldTypes.Str(value);
            return text is null || Whitespace.IsBlank(text) ? null : of(text);
        }, null);

    /// <summary>A nested model field.</summary>
    public T? Model<T>(string key, FieldRules rules, Func<object?, ParseContext, T> parse, string? alias = null)
        where T : class =>
        Read(key, rules, alias, value => value is null ? null : parse(value, _context), null);

    /// <summary>A <c>list[Model]</c> field: absent, <see langword="null"/> or nulled is empty.</summary>
    public IReadOnlyList<T> Models<T>(string key, FieldRules rules, Func<object?, ParseContext, T> parse, string? alias = null)
        where T : class =>
        ModelSupport.List(Read(key, rules, alias, value => ListOf(value, item => parse(item, _context)), null));

    /// <summary>A <c>list[str]</c> field: absent, <see langword="null"/> or nulled is empty.</summary>
    public IReadOnlyList<string> Strings(string key, FieldRules rules, string? alias = null) =>
        ModelSupport.List(Read(key, rules, alias, value => ListOf(value, FieldTypes.Str), null));

    /// <summary>A <c>list[object]</c> field: absent, <see langword="null"/> or nulled is empty.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Objects(string key, FieldRules rules, string? alias = null) =>
        ModelSupport.List(Read(key, rules, alias, value => ListOf(value, item => item is null
            ? null
            : item is IReadOnlyDictionary<string, object?> map
                ? ModelSupport.Object(map)
                : throw new ItemFailure([])), null));

    /// <summary>The record's redacted <c>Raw</c>.</summary>
    public IReadOnlyDictionary<string, object?> Raw() => ModelSupport.Raw(_wire);

    /// <summary>The record's <c>Extra</c>: the wire keys not in <paramref name="known"/>.</summary>
    public IReadOnlyDictionary<string, object?> Extra(FrozenSet<string> known) => ModelSupport.Extra(_wire, known);

    /// <summary>
    /// Ends the record: throws when a field failed, else reports the nulled lenient fields once and returns
    /// <paramref name="model"/>.
    /// </summary>
    /// <exception cref="ModelParseException">A required field is missing, a protected key failed, or a strict field
    /// failed.</exception>
    public T Finish<T>(T model)
    {
        string subject = _context.Subject(_model);
        if (_failed is not null)
        {
            throw new ModelParseException(_model, subject, [.. _failed], _protectedFailed);
        }

        if (_nulled is not null)
        {
            _context.OnLenientFields(subject, [.. _nulled]);
        }

        return model;
    }

    private TOut Read<TOut>(string key, FieldRules rules, string? alias, Func<object?, TOut> convert, TOut none)
    {
        if (!Present(key, alias, rules, out string at, out object? value))
        {
            return none;
        }

        try
        {
            return convert(value);
        }
        catch (Exception e) when (e is FieldParseException or ModelParseException or ItemFailure)
        {
            Fail(at, SubPaths(at, e), rules, nullable: true);
            return none;
        }
    }

    /// <summary>
    /// Whether the field is present: its wire key, else its alias (Python's <c>AliasChoices</c>). A missing required
    /// field fails the record.
    /// </summary>
    private bool Present(string key, string? alias, FieldRules rules, out string at, out object? value)
    {
        if (_wire.TryGetValue(key, out value))
        {
            at = key;
            return true;
        }

        if (alias is not null && _wire.TryGetValue(alias, out value))
        {
            at = alias;
            return true;
        }

        if ((rules & FieldRules.Required) != 0)
        {
            (_failed ??= new SortedSet<string>(StringComparer.Ordinal)).Add(key);
        }

        at = key;
        return false;
    }

    private void Fail(string key, IReadOnlyList<string> paths, FieldRules rules, bool nullable)
    {
        if ((rules & FieldRules.Protected) != 0)
        {
            _protectedFailed = true;
        }
        else if ((rules & FieldRules.Lenient) != 0 && nullable && !_nested)
        {
            (_nulled ??= new SortedSet<string>(StringComparer.Ordinal)).Add(key);
            return;
        }

        _failed ??= new SortedSet<string>(StringComparer.Ordinal);
        _failed.UnionWith(paths);
    }

    /// <summary>A JSON array parsed item by item; any failing or <see langword="null"/> item fails the list.</summary>
    private static IReadOnlyList<T>? ListOf<T>(object? value, Func<object?, T?> item)
        where T : class
    {
        if (value is null)
        {
            return null;
        }

        if (value is not IReadOnlyList<object?> items)
        {
            throw new ItemFailure([]);
        }

        var parsed = new T[items.Count];
        for (int i = 0; i < parsed.Length; i++)
        {
            string index = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                parsed[i] = item(items[i]) ?? throw new ItemFailure([index]);
            }
            catch (Exception e) when (e is FieldParseException or ModelParseException)
            {
                throw new ItemFailure(SubPaths(index, e));
            }
        }

        return ModelSupport.Own(parsed);
    }

    /// <summary>The dotted paths below <paramref name="prefix"/> named by a nested failure.</summary>
    private static string[] SubPaths(string prefix, Exception error)
    {
        IReadOnlyList<string> inner = error switch
        {
            ModelParseException record => record.Fields,
            ItemFailure item => item.Paths,
            _ => [],
        };
        return inner.Count == 0 ? [prefix] : [.. inner.Select(path => prefix + "." + path)];
    }

    /// <summary>A list that failed below its own level; carries the failing paths only.</summary>
    private sealed class ItemFailure(IReadOnlyList<string> paths) : Exception
    {
        public IReadOnlyList<string> Paths { get; } = paths;
    }
}
