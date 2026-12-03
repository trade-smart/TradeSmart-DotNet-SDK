namespace TradeSmartOnline.Sdk.Core.Json;

/// <summary>
/// Invalid JSON. The message names a position only, never any part of the input (a body can hold tokens), and there
/// is no inner exception (the reader's own messages quote input characters).
/// </summary>
internal sealed class JsonParseException : Exception
{
    /// <summary>Creates the exception; <paramref name="message"/> must not contain input text.</summary>
    public JsonParseException(string message)
        : base(message)
    {
    }
}
