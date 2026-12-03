namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>
/// Whitespace exactly as Python's <c>str.isspace()</c> / <c>str.strip()</c> define it: <see cref="char.IsWhiteSpace(char)"/>
/// (U+0009-000D, U+0020, U+0085, U+00A0 and the Unicode space, line and paragraph separators) plus U+001C-001F,
/// which Python counts and .NET does not.
/// </summary>
internal static class Whitespace
{
    /// <summary>Whether <paramref name="c"/> is whitespace for Python.</summary>
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\u001C' and <= '\u001F';

    /// <summary><paramref name="text"/> without leading and trailing whitespace (Python's <c>str.strip()</c>).</summary>
    public static string Strip(string text)
    {
        int start = 0;
        int end = text.Length;
        while (start < end && IsSpace(text[start]))
        {
            start++;
        }

        while (end > start && IsSpace(text[end - 1]))
        {
            end--;
        }

        return start == 0 && end == text.Length ? text : text[start..end];
    }

    /// <summary>Whether <paramref name="text"/> is empty or whitespace only.</summary>
    public static bool IsBlank(string text)
    {
        foreach (char c in text)
        {
            if (!IsSpace(c))
            {
                return false;
            }
        }

        return true;
    }
}
