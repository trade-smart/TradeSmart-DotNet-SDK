using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TradeSmartOnline.Sdk;

/// <summary>
/// A secret text value: an access token or a key (the contract's <c>secret str</c>). <see cref="ToString"/> is always
/// <c>***</c>; <see cref="Reveal"/> returns the value; equality compares the values in constant time.
/// </summary>
[DebuggerDisplay("***")]
public sealed class Secret : IEquatable<Secret>
{
    private readonly string _value;

    /// <summary>Wraps a secret value.</summary>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public Secret(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>The secret value itself. Never log it or put it in a message.</summary>
    /// <returns>The value.</returns>
    public string Reveal() => _value;

    /// <summary>
    /// Whether <paramref name="other"/> holds the same value, compared with
    /// <see cref="CryptographicOperations.FixedTimeEquals"/> (constant time for values of the same length).
    /// </summary>
    /// <param name="other">The other secret.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public bool Equals(Secret? other) =>
        other is not null && CryptographicOperations.FixedTimeEquals(Bytes(_value), Bytes(other._value));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as Secret);

    /// <inheritdoc/>
    public override int GetHashCode() => _value.GetHashCode(StringComparison.Ordinal);

    /// <summary>Always <c>***</c>, never the value.</summary>
    /// <returns><c>***</c>.</returns>
    public override string ToString() => "***";

    /// <summary>The value's UTF-16 code units as bytes (no encoding step, so any string compares exactly).</summary>
    private static ReadOnlySpan<byte> Bytes(string value) => MemoryMarshal.AsBytes(value.AsSpan());
}
