using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Instruments;

/// <summary>
/// Script-master parsing (contract §8.3; Python <c>instruments.load</c>), header-based only: no column name is assumed.
/// </summary>
/// <remarks>
/// <para>
/// UTF-8 with an optional byte-order mark. The delimiter is whichever of <c>, | TAB ;</c> occurs most in the first
/// non-blank line within the first 4096 characters; a tie goes to the first in that order; <c>,</c> when none occurs.
/// The CSV rules are those of Python's <c>csv</c> module (RFC 4180 style, not strict): a field that starts with <c>"</c>
/// is quoted (<c>""</c> inside it is one quote; the delimiter and line breaks inside it are literal; text after its
/// closing quote up to the next delimiter is appended), a quote anywhere else is literal, and <c>\n</c>, <c>\r</c> and
/// <c>\r\n</c> end a record. Rows whose cells are all blank are skipped; the first remaining row is the header; header
/// cells and values are trimmed (Python's <c>str.strip()</c>); a shorter row has no key for the missing columns, the
/// extra cells of a longer one are dropped, and with duplicate header names the last column wins (keeping the first
/// one's place).
/// </para>
/// <para>
/// A file that is not UTF-8 text, or not valid CSV (a NUL character, a field longer than <see cref="FieldLimit"/>
/// characters, Python's default limit), is a <see cref="ResponseParseException"/> (HTTP status 200, empty body) that asks
/// for the file to be deleted and downloaded again. Checked in the order of a whole-file check: UTF-8 first, then a NUL,
/// then the CSV, so a decoding error later in the file still wins.
/// </para>
/// <para>
/// The file is read streaming through one buffer. Each row is compact: the header's names, shared by every row, and one
/// array of values; a value repeated in its column (the exchange, the expiry, the lot size) is one shared string.
/// </para>
/// </remarks>
internal static class Parser
{
    /// <summary>Python's <c>csv.field_size_limit()</c> default.</summary>
    public const int FieldLimit = 131_072;

    /// <summary>The delimiter is chosen from the first non-blank line within this many characters (code points).</summary>
    private const int SampleCodePoints = 4096;

    /// <summary>The characters read at once.</summary>
    private const int BufferChars = 1 << 16;

    /// <summary>Distinct values shared per column; a column with more (tokens, symbols) shares only these.</summary>
    private const int SharedValuesPerColumn = 4096;

    private const char Bom = '\uFEFF';

    /// <summary>The delimiter candidates, in tie-break order.</summary>
    private static readonly char[] Delimiters = [',', '|', '\t', ';'];

    /// <summary>Reads and parses the script-master file at <paramref name="path"/>.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The data rows in file order (read-only).</returns>
    /// <exception cref="FileNotFoundException">The file (or its folder: <see cref="DirectoryNotFoundException"/>) does not exist.</exception>
    /// <exception cref="ResponseParseException">It is not UTF-8 text or not valid CSV.</exception>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        // Others may still replace or delete the file while it is read (a download's atomic move).
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferChars, FileOptions.SequentialScan);
        return Parse(stream, Path.GetFileName(path));
    }

    /// <summary>Parses a script master from <paramref name="stream"/>, streaming.</summary>
    /// <param name="stream">The file's bytes.</param>
    /// <param name="fileName">The file's name, for the error message only.</param>
    /// <returns>The data rows in file order (read-only).</returns>
    /// <exception cref="ResponseParseException">The bytes are not UTF-8 text or not valid CSV.</exception>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Parse(Stream stream, string fileName)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(fileName);
        using var reader = new StreamReader(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            detectEncodingFromByteOrderMarks: false,
            BufferChars,
            leaveOpen: true);
        var source = new Source(reader);
        try
        {
            try
            {
                return Rows(source);
            }
            catch (CsvException error)
            {
                bool nul = source.DrainSeesNul() || error.Nul; // drained first: a later decoding error wins
                throw ScriptMaster.ParseError(
                    "script master file " + fileName + " is not a valid script master ("
                    + (nul ? "line contains NUL" : error.Message) + "); delete it and download the instruments again");
            }
        }
        catch (DecoderFallbackException)
        {
            throw ScriptMaster.ParseError(
                "script master file " + fileName
                + " is not valid UTF-8 text; delete it and download the instruments again");
        }
    }

    /// <summary>
    /// The delimiter of <paramref name="text"/>: whichever of <c>, | TAB ;</c> occurs most in its first non-blank line
    /// within the first <see cref="SampleCodePoints"/> characters; a tie goes to the first in that order; <c>,</c> when
    /// none occurs.
    /// </summary>
    internal static char Delimiter(string text)
    {
        int cut = 0;
        for (int points = 0; cut < text.Length && points < SampleCodePoints; points++)
        {
            cut += char.IsHighSurrogate(text[cut]) && cut + 1 < text.Length && char.IsLowSurrogate(text[cut + 1]) ? 2 : 1;
        }

        string first = SplitLines(text[..cut]).FirstOrDefault(line => !Whitespace.IsBlank(line)) ?? "";
        char best = ',';
        int bestCount = 0;
        foreach (char candidate in Delimiters)
        {
            int count = first.Count(c => c == candidate);
            if (count > bestCount)
            {
                best = candidate;
                bestCount = count;
            }
        }

        return best;
    }

    private static ReadOnlyCollection<IReadOnlyDictionary<string, string>> Rows(Source source)
    {
        if (source.Peek() == Bom)
        {
            source.Next(); // one byte-order mark never becomes part of the first header
        }

        char delimiter = Delimiter(source.Head(2 * SampleCodePoints));
        RowBuilder? builder = null;
        var rows = new List<IReadOnlyDictionary<string, string>>();
        var raw = new List<string>();
        var field = new StringBuilder();
        while (source.Peek() >= 0)
        {
            raw.Clear();
            Record(source, delimiter, raw, field);
            if (raw.TrueForAll(Whitespace.IsBlank))
            {
                continue;
            }

            if (builder is null)
            {
                builder = new RowBuilder(raw);
                continue;
            }

            rows.Add(builder.Row(raw));
        }

        rows.TrimExcess();
        return rows.AsReadOnly();
    }

    /// <summary>The lines of <paramref name="text"/> at the breaks Python's <c>str.splitlines()</c> knows.</summary>
    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        int start = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c is '\n' or '\r' or '\u000B' or '\u000C' or '\u001C' or '\u001D' or '\u001E' or '\u0085' or '\u2028'
                or '\u2029')
            {
                lines.Add(text[start..i]);
                i += c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                start = i;
            }
            else
            {
                i++;
            }
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }

        return lines;
    }

    /// <summary>Reads one record into <paramref name="row"/>, split as Python's <c>csv.reader</c> splits it.</summary>
    private static void Record(Source input, char delimiter, List<string> row, StringBuilder value)
    {
        while (true)
        {
            value.Clear();
            int c;
            if (input.Peek() == '"')
            {
                input.Next();
                while ((c = input.Peek()) >= 0)
                {
                    input.Next();
                    if (c != '"')
                    {
                        Append(value, (char)c);
                        continue;
                    }

                    if (input.Peek() == '"')
                    {
                        input.Next();
                        Append(value, '"');
                        continue;
                    }

                    // The closing quote: the rest up to a delimiter or a line break is literal.
                    while ((c = input.Peek()) >= 0 && !EndsField(c, delimiter))
                    {
                        input.Next();
                        Append(value, (char)c);
                    }

                    break;
                }

                // An unterminated quoted field ends with the text (not strict).
            }
            else
            {
                while ((c = input.Peek()) >= 0 && !EndsField(c, delimiter))
                {
                    input.Next();
                    Append(value, (char)c);
                }
            }

            row.Add(value.ToString());
            c = input.Next();
            if (c < 0)
            {
                return;
            }

            if (c == delimiter)
            {
                if (input.Peek() < 0)
                {
                    row.Add(""); // a delimiter at the very end opens one more (empty) field
                    return;
                }

                continue;
            }

            if (c == '\r' && input.Peek() == '\n')
            {
                input.Next();
            }

            return;
        }
    }

    /// <summary>Appends <paramref name="c"/>, refusing a field past <see cref="FieldLimit"/> before it grows further.</summary>
    private static void Append(StringBuilder value, char c)
    {
        if (value.Length >= FieldLimit)
        {
            throw new CsvException(
                "field larger than field limit (" + FieldLimit.ToString(CultureInfo.InvariantCulture) + ")", nul: false);
        }

        value.Append(c);
    }

    private static bool EndsField(int c, char delimiter) => c == delimiter || c == '\n' || c == '\r';

    /// <summary>Not valid CSV for the parser.</summary>
    [SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Never leaves the parser.")]
    [SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Never leaves the parser.")]
    private sealed class CsvException(string message, bool nul) : Exception(message)
    {
        public bool Nul { get; } = nul;
    }

    /// <summary>
    /// The decoded text, read through one buffer. A NUL character anywhere is refused as soon as it is read; a decoding
    /// error is a <see cref="DecoderFallbackException"/> from the reader.
    /// </summary>
    private sealed class Source(TextReader reader)
    {
        private readonly char[] _buffer = new char[BufferChars];
        private int _pos;
        private int _limit;
        private bool _end;

        /// <summary>The next character, or -1 at the end.</summary>
        public int Peek() => _pos == _limit && !Fill() ? -1 : _buffer[_pos];

        /// <summary>Takes the next character, or -1 at the end.</summary>
        public int Next()
        {
            int c = Peek();
            if (c >= 0)
            {
                _pos++;
            }

            return c;
        }

        /// <summary>The next <paramref name="count"/> characters (fewer at the end), without taking them.</summary>
        public string Head(int count)
        {
            while (_limit - _pos < count && Fill())
            {
                // reading
            }

            return new string(_buffer, _pos, Math.Min(count, _limit - _pos));
        }

        /// <summary>Reads the rest of the text after a CSV error, so a decoding error later in the file still wins.</summary>
        /// <returns>Whether a NUL character was read.</returns>
        public bool DrainSeesNul()
        {
            bool nul = false;
            int read;
            while ((read = reader.Read(_buffer, 0, _buffer.Length)) > 0)
            {
                nul |= Array.IndexOf(_buffer, '\0', 0, read) >= 0;
            }

            return nul;
        }

        /// <summary>Reads more; <see langword="false"/> at the end. Keeps the characters not yet taken.</summary>
        private bool Fill()
        {
            if (_end)
            {
                return false;
            }

            if (_pos > 0)
            {
                Array.Copy(_buffer, _pos, _buffer, 0, _limit - _pos);
                _limit -= _pos;
                _pos = 0;
            }

            int read = reader.Read(_buffer, _limit, _buffer.Length - _limit);
            if (read <= 0)
            {
                _end = true;
                return false;
            }

            if (Array.IndexOf(_buffer, '\0', _limit, read) >= 0)
            {
                throw new CsvException("line contains NUL", nul: true);
            }

            _limit += read;
            return true;
        }
    }

    /// <summary>The header of one file: its distinct names in order of first appearance. Shared by its rows.</summary>
    private sealed class Layout(string[] keys, Dictionary<string, int> slots)
    {
        public string[] Keys { get; } = keys;

        public Dictionary<string, int> Slots { get; } = slots;
    }

    /// <summary>Builds the rows of one file, sharing the repeated values of each column while parsing.</summary>
    private sealed class RowBuilder
    {
        private readonly Layout _layout;

        /// <summary>The slot (index into the layout's keys) of each header column.</summary>
        private readonly int[] _slotOfColumn;

        /// <summary>Per slot: the values seen so far, each kept once (at most <see cref="SharedValuesPerColumn"/>).</summary>
        private readonly Dictionary<string, string>[] _shared;

        public RowBuilder(List<string> header)
        {
            var slots = new Dictionary<string, int>(StringComparer.Ordinal);
            var keys = new List<string>();
            _slotOfColumn = new int[header.Count];
            for (int k = 0; k < header.Count; k++)
            {
                string name = Whitespace.Strip(header[k]);
                if (!slots.TryGetValue(name, out int slot))
                {
                    slot = keys.Count;
                    slots[name] = slot;
                    keys.Add(name);
                }

                _slotOfColumn[k] = slot;
            }

            _layout = new Layout([.. keys], slots);
            _shared = [.. keys.Select(_ => new Dictionary<string, string>(StringComparer.Ordinal))];
        }

        public Row Row(List<string> raw)
        {
            string?[] cells = new string?[_layout.Keys.Length];
            int width = Math.Min(_slotOfColumn.Length, raw.Count);
            for (int k = 0; k < width; k++)
            {
                int slot = _slotOfColumn[k];
                cells[slot] = Share(slot, Whitespace.Strip(raw[k]));
            }

            return new Row(_layout, cells);
        }

        private string Share(int slot, string value)
        {
            Dictionary<string, string> pool = _shared[slot];
            if (pool.TryGetValue(value, out string? kept))
            {
                return kept;
            }

            if (pool.Count < SharedValuesPerColumn)
            {
                pool[value] = value;
            }

            return value;
        }
    }

    /// <summary>
    /// One row: a read-only dictionary over the shared <see cref="Layout"/> and this row's values (<see langword="null"/>
    /// for a column the row does not have), enumerated in header order.
    /// </summary>
    private sealed class Row : IReadOnlyDictionary<string, string>
    {
        private readonly Layout _layout;
        private readonly string?[] _cells;

        public Row(Layout layout, string?[] cells)
        {
            _layout = layout;
            _cells = cells;
            Count = cells.Count(cell => cell is not null);
        }

        public int Count { get; }

        public IEnumerable<string> Keys => this.Select(pair => pair.Key);

        public IEnumerable<string> Values => this.Select(pair => pair.Value);

        public string this[string key] =>
            TryGetValue(key, out string? value) ? value : throw new KeyNotFoundException("no column of that name in this row");

        public bool ContainsKey(string key) => TryGetValue(key, out _);

        public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value)
        {
            ArgumentNullException.ThrowIfNull(key);
            value = _layout.Slots.TryGetValue(key, out int slot) ? _cells[slot] : null;
            return value is not null;
        }

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
        {
            for (int slot = 0; slot < _cells.Length; slot++)
            {
                if (_cells[slot] is { } value)
                {
                    yield return new KeyValuePair<string, string>(_layout.Keys[slot], value);
                }
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
