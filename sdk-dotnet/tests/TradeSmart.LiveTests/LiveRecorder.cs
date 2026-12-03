using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TradeSmartOnline.Sdk.LiveTests;

/// <summary>
/// Records what a live run observed (response shapes, latencies, counts) as JSON lines in the git-ignored
/// <c>sdk-dotnet/.live-results/</c>. Local only, never public, never in the test output.
/// <para>
/// Account ids never reach the file: a field named <c>client_id</c>, <c>user_id</c>, <c>account_id</c>, <c>uid</c> or
/// <c>actid</c> (any case, with or without <c>_</c>, so <c>ClientId</c> too) becomes <c>&lt;name&gt;_matches</c>, a
/// boolean telling whether it equals one of the run's own ids. Secret-valued keys are redacted. A model's <c>Raw</c>
/// and <c>Extra</c> maps (the same data again, under the wire names) are left out. Nothing here touches the network.
/// </para>
/// </summary>
public static partial class LiveRecorder
{
    private const string Redacted = "<redacted>";
    private const int LongValue = 24;
    private const int MaxDepth = 12;

    private static readonly HashSet<string> IdKeys = new(StringComparer.Ordinal)
    {
        "clientid", "userid", "accountid", "uid", "actid",
    };

    private static readonly HashSet<string> SecretKeys = new(StringComparer.Ordinal)
    {
        "accesstoken", "susertoken", "secret", "secretkey", "apikey", "appkey", "checksum", "code", "authcode",
        "authorization", "password", "refreshtoken", "sessionid", "jdata", "jkey", "key",
    };

    /// <summary>The properties a model has that are not its fields.</summary>
    private static readonly HashSet<string> SkippedProperties = new(StringComparer.Ordinal)
    {
        "Raw", "Extra", "EqualityContract",
    };

    /// <summary>The default folder: <c>.live-results/</c> in <c>sdk-dotnet/</c> (the folder holding <c>TradeSmart.slnx</c>).</summary>
    public static string ResultsFolder => Path.Combine(SdkRoot(), ".live-results");

    /// <summary>
    /// Appends one sanitised JSON line (<c>at</c>, <c>test</c>, then <paramref name="data"/>) to
    /// <c>&lt;folder&gt;/&lt;suite&gt;.jsonl</c> and returns the file written.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="suite"/> is not a plain file name.</exception>
    public static string Record(
        string suite,
        string test,
        IReadOnlyDictionary<string, object?> data,
        IReadOnlyCollection<string> ownIds,
        string? folder = null)
    {
        if (!SuiteName().IsMatch(suite))
        {
            throw new ArgumentException("suite must be a plain file name", nameof(suite));
        }

        folder ??= ResultsFolder;
        var line = new Dictionary<string, object?> { ["at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), ["test"] = test };
        if (Sanitize(data, ownIds) is IReadOnlyDictionary<string, object?> clean)
        {
            foreach ((string key, object? value) in clean)
            {
                line[key] = value;
            }
        }

        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, suite + ".jsonl");
        File.AppendAllText(file, ToJson(line) + "\n", new UTF8Encoding(false));
        return file;
    }

    /// <summary>
    /// A copy of <paramref name="value"/> that is safe to write: ids as <c>*_matches</c>, secrets redacted, models as
    /// maps of their properties (without <c>Raw</c> and <c>Extra</c>); strings, booleans, whole numbers and decimals as
    /// they are; times and anything else as invariant text.
    /// </summary>
    public static object? Sanitize(object? value, IReadOnlyCollection<string> ownIds) => Sanitize(value, ownIds, 0);

    /// <summary>
    /// The shape of <paramref name="value"/>: types and list lengths, never values (<c>"string"</c>, <c>"decimal"</c>,
    /// <c>"number"</c>, <c>"boolean"</c>, <c>"date"</c>, <c>"null"</c>; a list as <c>[shape of the first, "length n"]</c>
    /// or <c>["empty"]</c>; a map or model as its keys' shapes, ids as <c>*_matches</c>).
    /// </summary>
    public static object ShapeOf(object? value, IReadOnlyCollection<string> ownIds) => ShapeOf(value, ownIds, 0);

    private static object? Sanitize(object? value, IReadOnlyCollection<string> ownIds, int depth)
    {
        switch (value)
        {
            case null or string or bool or int or long or decimal:
                return value;
            case DateTimeOffset or DateTime or DateOnly or TimeOnly or TimeSpan:
                return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        if (depth > MaxDepth)
        {
            return "<too deep>";
        }

        if (Fields(value) is { } fields)
        {
            var output = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach ((string key, object? item) in fields)
            {
                if (IdKeys.Contains(Normalize(key)))
                {
                    output[key + "_matches"] = MatchesOwn(item, ownIds);
                }
                else
                {
                    output[key] = IsSecret(key, item) ? Redacted : Sanitize(item, ownIds, depth + 1);
                }
            }

            return output;
        }

        if (value is IEnumerable list)
        {
            return list.Cast<object?>().Select(item => Sanitize(item, ownIds, depth + 1)).ToList();
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static object ShapeOf(object? value, IReadOnlyCollection<string> ownIds, int depth)
    {
        switch (value)
        {
            case null:
                return "null";
            case decimal:
                return "decimal";
            case bool:
                return "boolean";
            case byte or sbyte or short or ushort or int or uint or long or ulong or double or float:
                return "number";
            case DateTimeOffset or DateTime or DateOnly or TimeOnly:
                return "date";
            case string:
                return "string";
        }

        if (depth > MaxDepth)
        {
            return "<too deep>";
        }

        if (Fields(value) is { } fields)
        {
            var output = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach ((string key, object? item) in fields)
            {
                if (IdKeys.Contains(Normalize(key)))
                {
                    output[key + "_matches"] = MatchesOwn(item, ownIds);
                }
                else
                {
                    output[key] = ShapeOf(item, ownIds, depth + 1);
                }
            }

            return output;
        }

        if (value is IEnumerable list)
        {
            object?[] items = [.. list.Cast<object?>()];
            return items.Length == 0
                ? new List<object?> { "empty" }
                : new List<object?> { ShapeOf(items[0], ownIds, depth + 1), "length " + items.Length.ToString(CultureInfo.InvariantCulture) };
        }

        return "string"; // the open enums and other values that print as text
    }

    /// <summary>
    /// A map's entries, or a model's public properties (without <c>Raw</c>, <c>Extra</c>, <c>EqualityContract</c>);
    /// <see langword="null"/> for a list, a value that prints as text (the open enums), or a framework type.
    /// </summary>
    private static List<(string Key, object? Value)>? Fields(object value)
    {
        if (value is IDictionary dictionary)
        {
            // The dictionary enumerator yields entries even where the plain enumerator yields KeyValuePair values.
            var entries = new List<(string, object?)>();
            IDictionaryEnumerator entry = dictionary.GetEnumerator();
            while (entry.MoveNext())
            {
                entries.Add((Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "", entry.Value));
            }

            return entries;
        }

        Type type = value.GetType();
        Type? pairs = type.GetInterfaces().FirstOrDefault(face =>
            face.IsGenericType
            && face.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            && face.GetGenericArguments()[0] is { IsGenericType: true } element
            && element.GetGenericTypeDefinition() == typeof(KeyValuePair<,>));
        if (pairs is not null)
        {
            var output = new List<(string, object?)>();
            foreach (object? pair in (IEnumerable)value)
            {
                Type pairType = pair!.GetType();
                object? key = pairType.GetProperty("Key")!.GetValue(pair);
                output.Add((Convert.ToString(key, CultureInfo.InvariantCulture) ?? "", pairType.GetProperty("Value")!.GetValue(pair)));
            }

            return output;
        }

        if (value is IEnumerable || IsTextLike(type))
        {
            return null;
        }

        return [.. type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0 && !SkippedProperties.Contains(property.Name))
            .Select(property => (property.Name, property.GetValue(value)))];
    }

    /// <summary>A type written as text: the framework's own types, the SDK's open enums, and real enums.</summary>
    private static bool IsTextLike(Type type) =>
        type.IsEnum
        || type.IsPrimitive
        || (type.Namespace ?? "").StartsWith("System", StringComparison.Ordinal)
        || type.Namespace == "TradeSmartOnline.Sdk.Enums";

    private static string Normalize(string key) => key.ToLowerInvariant().Replace("_", "", StringComparison.Ordinal);

    private static bool IsSecret(string key, object? value)
    {
        string normalized = Normalize(key);
        if (SecretKeys.Contains(normalized))
        {
            return true;
        }

        // A bare "token" is usually an instrument token (the script master's column): redacted only when the value
        // looks secret.
        return normalized == "token"
            && value is string text
            && (text.Length >= LongValue || text.StartsWith("bearer ", StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesOwn(object? value, IReadOnlyCollection<string> ownIds) =>
        value is string text && text.Length > 0 && ownIds.Contains(text);

    private static string ToJson(object? value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, value);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case int number:
                writer.WriteNumberValue(number);
                break;
            case long number:
                writer.WriteNumberValue(number);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case IReadOnlyDictionary<string, object?> map:
                writer.WriteStartObject();
                foreach ((string key, object? item) in map)
                {
                    writer.WritePropertyName(key);
                    Write(writer, item);
                }

                writer.WriteEndObject();
                break;
            case IEnumerable list:
                writer.WriteStartArray();
                foreach (object? item in list)
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static string SdkRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "TradeSmart.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("TradeSmart.slnx not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex SuiteName();
}
