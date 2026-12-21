using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The App Key and Secret key saved per client id by the login command (contract §6.7), shared with the Python,
/// JavaScript and Java login commands: <see cref="FileName"/> in the folder of the token file, holding
/// <c>{"version": 1, "clients": {"&lt;client id&gt;": {"app_key": "...", "secret_key": "..."}}}</c>.
/// </summary>
/// <remarks>
/// <para>
/// An entry may hold one key only. Client ids are matched ignoring case. Written and read like the token file
/// (<see cref="TokenFile.WritePrivate"/>, <see cref="TokenFile.ReadPrivateText"/>: on Unix folder <c>0700</c>, file
/// <c>0600</c>, atomic replace, and a file open to group or others refused; on Windows an owner-only access list with
/// nothing inherited, set when the file is written, not checked when it is read). The text written is exactly what Python's <c>json.dumps(..., indent=2)</c> writes, so the SDKs rewrite
/// one another's files byte for byte; fields this format does not know are dropped on a rewrite, as Python does.
/// </para>
/// <para>
/// <b>Not encrypted</b>: whoever can read the file can read the keys. No locking: two saves at the same moment may lose
/// one entry (the last write wins). Nothing here logs; messages name the file, never its contents, and
/// <see cref="SavedKeys"/> never shows the keys.
/// </para>
/// </remarks>
internal static class KeyFile
{
    /// <summary>The file name, beside the token file.</summary>
    public const string FileName = "credentials.json";

    /// <summary>The sandbox's file name, beside its token file.</summary>
    public const string SandboxFileName = "sandbox-credentials.json";

    private const string AppKeyField = "app_key";
    private const string SecretKeyField = "secret_key";
    private static readonly string[] Fields = [AppKeyField, SecretKeyField];

    /// <summary>The saved-keys file name of <paramref name="environment"/>.</summary>
    /// <param name="environment">The environment.</param>
    /// <returns><see cref="FileName"/> or <see cref="SandboxFileName"/>.</returns>
    public static string FileNameOf(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? SandboxFileName : FileName;

    /// <summary>The saved-keys file of <paramref name="environment"/> in the folder of <paramref name="tokenFile"/>.</summary>
    /// <param name="tokenFile">The token file in use.</param>
    /// <param name="environment">The environment (production by default).</param>
    /// <returns>The environment's file name beside it.</returns>
    public static string PathFor(string tokenFile, TradeSmartEnvironment environment = TradeSmartEnvironment.Production)
    {
        ArgumentNullException.ThrowIfNull(tokenFile);
        return Path.Join(Path.GetDirectoryName(tokenFile) ?? tokenFile, FileNameOf(environment));
    }

    /// <summary>The keys saved for <paramref name="clientId"/> (case ignored), with this host's platform rules.</summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="clientId">The client id.</param>
    /// <returns>The keys, or <see langword="null"/> when there is no file or no entry.</returns>
    /// <exception cref="KeyFileException">The file exists but cannot be used.</exception>
    public static SavedKeys? Read(string path, string clientId) =>
        Read(path, clientId, ProcessEnvironment.CurrentPlatform);

    /// <summary>The keys saved for <paramref name="clientId"/> (case ignored; the first match in file order).</summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="clientId">The client id.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <returns>The keys, or <see langword="null"/> when there is no file or no entry.</returns>
    /// <exception cref="KeyFileException">The file exists but cannot be used.</exception>
    public static SavedKeys? Read(string path, string clientId, Platform platform)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        OrderedDictionary<string, OrderedDictionary<string, string>> entries = Load(path, platform);
        List<string> names = Matching(entries, clientId);
        if (names.Count == 0)
        {
            return null;
        }

        OrderedDictionary<string, string> entry = entries[names[0]];
        string? secret = entry.GetValueOrDefault(SecretKeyField);
        return new SavedKeys(entry.GetValueOrDefault(AppKeyField), secret is null ? null : new Secret(secret));
    }

    /// <summary>The client ids with saved keys, sorted, with this host's platform rules.</summary>
    /// <param name="path">The saved-keys file.</param>
    /// <returns>The ids, empty when there is no file.</returns>
    /// <exception cref="KeyFileException">The file exists but cannot be used.</exception>
    public static IReadOnlyList<string> ClientIds(string path) => ClientIds(path, ProcessEnvironment.CurrentPlatform);

    /// <summary>The client ids with saved keys, sorted by code point (Python's <c>sorted</c>).</summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <returns>The ids, empty when there is no file.</returns>
    /// <exception cref="KeyFileException">The file exists but cannot be used.</exception>
    public static IReadOnlyList<string> ClientIds(string path, Platform platform) =>
        Array.AsReadOnly([.. Load(path, platform).Keys.Order(CodePointComparer.Instance)]);

    /// <summary>Saves the given keys for <paramref name="clientId"/> with this host's platform rules.</summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="clientId">The client id, as the server spells it.</param>
    /// <param name="appKey">The App Key, or <see langword="null"/> to keep the saved one.</param>
    /// <param name="secretKey">The Secret key, or <see langword="null"/> to keep the saved one.</param>
    /// <returns><paramref name="path"/>.</returns>
    /// <exception cref="ArgumentException">
    /// There is nothing to save, the client id is blank, or a value holds an unpaired surrogate (nothing is written).
    /// </exception>
    /// <exception cref="KeyFileException">The existing file cannot be used (it is never overwritten).</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public static string Save(string path, string clientId, string? appKey, string? secretKey) =>
        Save(path, clientId, appKey, secretKey, ProcessEnvironment.CurrentPlatform);

    /// <summary>
    /// Saves the given keys for <paramref name="clientId"/>; other client ids' entries and a key not given are kept.
    /// Every entry spelt differently (case) is merged into one under <paramref name="clientId"/>'s spelling, re-added
    /// last. Keys and the client id are trimmed; a blank key counts as not given.
    /// </summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="clientId">The client id, as the server spells it.</param>
    /// <param name="appKey">The App Key, or <see langword="null"/> to keep the saved one.</param>
    /// <param name="secretKey">The Secret key, or <see langword="null"/> to keep the saved one.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <param name="afterTempWritten">A test seam called with the temp file's path before the move.</param>
    /// <param name="folderCheck">What to do about an existing folder open to group or others; <see langword="null"/>: nothing.</param>
    /// <returns><paramref name="path"/>.</returns>
    /// <exception cref="ArgumentException">
    /// There is nothing to save, the client id is blank, or a value holds an unpaired surrogate (nothing is written).
    /// </exception>
    /// <exception cref="KeyFileException">The existing file cannot be used (it is never overwritten).</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public static string Save(
        string path,
        string clientId,
        string? appKey,
        string? secretKey,
        Platform platform,
        Action<string>? afterTempWritten = null,
        FolderCheck? folderCheck = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(clientId);
        // An unpaired surrogate would be written as a \udXXX escape that the reader refuses, making the whole file
        // unreadable; refuse it here instead (the message never shows the value).
        RequireWellFormed(clientId, nameof(clientId));
        RequireWellFormed(appKey, nameof(appKey));
        RequireWellFormed(secretKey, nameof(secretKey));
        var given = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        if (appKey is not null && !Whitespace.IsBlank(appKey))
        {
            given.Add(AppKeyField, Whitespace.Strip(appKey));
        }

        if (secretKey is not null && !Whitespace.IsBlank(secretKey))
        {
            given.Add(SecretKeyField, Whitespace.Strip(secretKey));
        }

        if (given.Count == 0)
        {
            throw new ArgumentException("nothing to save: give appKey and/or secretKey", nameof(appKey));
        }

        if (Whitespace.IsBlank(clientId))
        {
            throw new ArgumentException("the client id is blank", nameof(clientId));
        }

        OrderedDictionary<string, OrderedDictionary<string, string>> entries = Load(path, platform);
        var merged = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in Matching(entries, clientId))
        {
            foreach ((string field, string value) in entries[name])
            {
                merged[field] = value;
            }

            entries.Remove(name);
        }

        foreach ((string field, string value) in given)
        {
            merged[field] = value;
        }

        entries[Whitespace.Strip(clientId)] = merged;
        TokenFile.WritePrivate(path, Encoding.ASCII.GetBytes(Serialize(entries)), platform, afterTempWritten, folderCheck: folderCheck);
        return path;
    }

    /// <summary>An <see cref="ArgumentException"/> naming <paramref name="parameter"/> when the text holds an unpaired surrogate.</summary>
    private static void RequireWellFormed(string? text, string parameter)
    {
        if (text is null)
        {
            return;
        }

        ReadOnlySpan<char> rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out _, out int used) != System.Buffers.OperationStatus.Done)
            {
                throw new ArgumentException("the text is not valid UTF-16 (an unpaired surrogate)", parameter);
            }

            rest = rest[used..];
        }
    }

    /// <summary>Removes the keys of <paramref name="clientId"/> with this host's platform rules.</summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="clientId">The client id.</param>
    /// <returns><see langword="false"/> when none were saved.</returns>
    /// <exception cref="KeyFileException">The file exists but cannot be used (it is not changed).</exception>
    /// <exception cref="IOException">The file cannot be written or removed.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written or removed.</exception>
    public static bool Forget(string path, string clientId) => Forget(path, clientId, ProcessEnvironment.CurrentPlatform);

    /// <summary>
    /// Removes the keys of <paramref name="clientId"/> (every entry matching it ignoring case). The file is removed when
    /// no entry is left.
    /// </summary>
    /// <param name="path">The saved-keys file.</param>
    /// <param name="clientId">The client id.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <param name="folderCheck">What to do about an existing folder open to group or others; <see langword="null"/>: nothing.</param>
    /// <returns><see langword="false"/> when none were saved.</returns>
    /// <exception cref="KeyFileException">The file exists but cannot be used (it is not changed).</exception>
    /// <exception cref="IOException">The file cannot be written or removed.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written or removed.</exception>
    public static bool Forget(string path, string clientId, Platform platform, FolderCheck? folderCheck = null)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        OrderedDictionary<string, OrderedDictionary<string, string>> entries = Load(path, platform);
        List<string> names = Matching(entries, clientId);
        if (names.Count == 0)
        {
            return false;
        }

        foreach (string name in names)
        {
            entries.Remove(name);
        }

        if (entries.Count == 0)
        {
            File.Delete(path);
        }
        else
        {
            TokenFile.WritePrivate(path, Encoding.ASCII.GetBytes(Serialize(entries)), platform, folderCheck: folderCheck);
        }

        return true;
    }

    /// <summary>Removes the whole file, whatever it holds (a link is removed, not its target).</summary>
    /// <remarks>
    /// The check and the removal are two steps: a file another process removes between them still returns
    /// <see langword="true"/>, and a folder link (a Windows junction) at the path is refused by the system with
    /// <see cref="UnauthorizedAccessException"/> or <see cref="IOException"/>.
    /// </remarks>
    /// <param name="path">The saved-keys file.</param>
    /// <returns><see langword="false"/> when there was none.</returns>
    /// <exception cref="IOException">It cannot be removed, or is a folder.</exception>
    /// <exception cref="UnauthorizedAccessException">It cannot be removed.</exception>
    public static bool Delete(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var info = new FileInfo(path);
        if (info.LinkTarget is null)
        {
            if (Directory.Exists(path))
            {
                throw new IOException("the saved keys at " + path + " is a folder, not a file");
            }

            if (!info.Exists)
            {
                return false;
            }
        }

        File.Delete(path);
        return true;
    }

    // ---- read ------------------------------------------------------------------------------------------

    private static KeyFileException Refuse(string path, string problem) => new("the saved keys at " + path + " " + problem);

    /// <summary>Every entry in file order (empty when there is no file); each holds one or both keys, trimmed.</summary>
    private static OrderedDictionary<string, OrderedDictionary<string, string>> Load(string path, Platform platform)
    {
        ArgumentNullException.ThrowIfNull(path);
        string? text = TokenFile.ReadPrivateText(path, platform, problem => Refuse(path, problem));
        var entries = new OrderedDictionary<string, OrderedDictionary<string, string>>(StringComparer.Ordinal);
        if (text is null)
        {
            return entries;
        }

        object? data;
        try
        {
            // Nesting deeper than the reader allows is refused here, as Python's RecursionError is.
            data = JsonReader.Parse(text);
        }
        catch (JsonParseException)
        {
            throw Refuse(path, "are not valid JSON");
        }

        if (data is not OrderedMap document || !document.ContainsKey("version"))
        {
            throw Refuse(path, "are not a saved-keys file of this SDK");
        }

        if (!IsVersionOne(document["version"]))
        {
            throw Refuse(path, "use a format this version of the SDK does not know");
        }

        if (!document.TryGetValue("clients", out object? clientsValue) || clientsValue is not OrderedMap clients)
        {
            throw Refuse(path, "are not in the expected format");
        }

        foreach ((string id, object? value) in clients)
        {
            if (Whitespace.IsBlank(id) || value is not OrderedMap entry)
            {
                throw Refuse(path, "are not in the expected format");
            }

            var keys = new OrderedDictionary<string, string>(StringComparer.Ordinal);
            foreach (string field in Fields)
            {
                if (!entry.TryGetValue(field, out object? fieldValue) || fieldValue is null)
                {
                    continue;
                }

                if (fieldValue is not string key || Whitespace.IsBlank(key))
                {
                    throw Refuse(path, "are not in the expected format");
                }

                keys.Add(field, Whitespace.Strip(key));
            }

            if (keys.Count == 0)
            {
                throw Refuse(path, "are not in the expected format");
            }

            // Two ids equal once trimmed: the later entry wins at the first one's place, as in a Python dict.
            entries[Whitespace.Strip(id)] = keys;
        }

        return entries;
    }

    /// <summary>A JSON number equal to 1 (<c>1</c>, <c>1.0</c>, <c>1e0</c>), as Python compares it; never a boolean.</summary>
    private static bool IsVersionOne(object? value) =>
        value is JsonNumber number
        && decimal.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal version)
        && version == 1m;

    /// <summary>The names of <paramref name="entries"/> that match <paramref name="clientId"/> ignoring case.</summary>
    private static List<string> Matching(
        OrderedDictionary<string, OrderedDictionary<string, string>> entries, string clientId)
    {
        string wanted = Fold(clientId);
        return [.. entries.Keys.Where(name => string.Equals(Fold(name), wanted, StringComparison.Ordinal))];
    }

    /// <summary>
    /// Trimmed and case-folded, close to Python's <c>str.casefold()</c>: both agree on ASCII client ids (TradeSmart's);
    /// Python's full folding also expands some letters (the German sharp s to <c>ss</c>), which this one does not.
    /// </summary>
    private static string Fold(string text) => Whitespace.Strip(text).ToUpperInvariant().ToLowerInvariant();

    // ---- write -----------------------------------------------------------------------------------------

    /// <summary>
    /// The text Python's <c>json.dumps({"version": 1, "clients": ...}, indent=2)</c> writes: 2-space indent,
    /// <c>": "</c> and <c>","</c> separators, entries and fields in their order, no trailing newline, ASCII only
    /// (<c>ensure_ascii</c>).
    /// </summary>
    private static string Serialize(OrderedDictionary<string, OrderedDictionary<string, string>> entries)
    {
        var json = new StringBuilder("{\n  \"version\": 1,\n  \"clients\": ");
        if (entries.Count == 0)
        {
            json.Append("{}");
        }
        else
        {
            json.Append("{\n");
            bool firstEntry = true;
            foreach ((string id, OrderedDictionary<string, string> fields) in entries)
            {
                json.Append(firstEntry ? "    " : ",\n    ");
                firstEntry = false;
                Quoted(json, id).Append(": {\n");
                bool firstField = true;
                foreach ((string field, string value) in fields)
                {
                    json.Append(firstField ? "      " : ",\n      ");
                    firstField = false;
                    Quoted(Quoted(json, field).Append(": "), value);
                }

                json.Append("\n    }");
            }

            json.Append("\n  }");
        }

        return json.Append("\n}").ToString();
    }

    /// <summary>A JSON string as Python's <c>ensure_ascii</c> writes it (UTF-16 units, lower-case hex).</summary>
    private static StringBuilder Quoted(StringBuilder json, string text)
    {
        json.Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"':
                    json.Append("\\\"");
                    break;
                case '\\':
                    json.Append(@"\\");
                    break;
                case '\n':
                    json.Append(@"\n");
                    break;
                case '\r':
                    json.Append(@"\r");
                    break;
                case '\t':
                    json.Append(@"\t");
                    break;
                case '\b':
                    json.Append(@"\b");
                    break;
                case '\f':
                    json.Append(@"\f");
                    break;
                default:
                    if (c is < ' ' or > '~')
                    {
                        json.Append(@"\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        json.Append(c);
                    }

                    break;
            }
        }

        return json.Append('"');
    }

    /// <summary>Orders strings by Unicode code point, as Python compares <c>str</c> (not by UTF-16 unit).</summary>
    private sealed class CodePointComparer : IComparer<string>
    {
        public static readonly CodePointComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (x is null || y is null)
            {
                return x is null ? (y is null ? 0 : -1) : 1;
            }

            StringRuneEnumerator left = x.EnumerateRunes();
            StringRuneEnumerator right = y.EnumerateRunes();
            while (true)
            {
                bool moreLeft = left.MoveNext();
                bool moreRight = right.MoveNext();
                if (!moreLeft || !moreRight)
                {
                    return moreLeft ? 1 : (moreRight ? -1 : 0);
                }

                int order = left.Current.Value.CompareTo(right.Current.Value);
                if (order != 0)
                {
                    return order;
                }
            }
        }
    }
}

/// <summary>The keys saved for one client id (contract §6.7); either may be <see langword="null"/> (not saved).</summary>
/// <param name="AppKey">The App Key.</param>
/// <param name="SecretKey">The Secret key.</param>
internal sealed record SavedKeys(string? AppKey, Secret? SecretKey)
{
    /// <summary>Shows <c>***</c> for a saved key and <c>null</c> for a missing one, never a key.</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("AppKey = ").Append(AppKey is null ? "null" : "***");
        builder.Append(", SecretKey = ").Append(SecretKey is null ? "null" : "***");
        return true;
    }
}
