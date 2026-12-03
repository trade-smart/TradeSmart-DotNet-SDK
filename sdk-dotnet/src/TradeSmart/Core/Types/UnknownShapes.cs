namespace TradeSmartOnline.Sdk.Core.Types;

/// <summary>
/// The unrecognised date-time shapes already reported: each shape once, at most <see cref="MaxShapes"/> shapes, so a
/// feed of ever-new shapes cannot grow memory or logs (contract §7.1). Thread-safe.
/// </summary>
internal sealed class UnknownShapes
{
    /// <summary>The most shapes one registry ever reports.</summary>
    public const int MaxShapes = 50;

    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The registry the field types use (one per process, as Python's module-level set).</summary>
    public static UnknownShapes Default { get; } = new();

    /// <summary>
    /// Records <paramref name="shape"/>; <see langword="true"/> when it should be reported now (not seen before and
    /// the registry not full).
    /// </summary>
    public bool FirstReport(string shape)
    {
        lock (_gate)
        {
            return _reported.Count < MaxShapes && _reported.Add(shape);
        }
    }
}
