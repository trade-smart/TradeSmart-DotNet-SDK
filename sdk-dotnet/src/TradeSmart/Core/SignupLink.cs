namespace TradeSmartOnline.Sdk.Core;

/// <summary>
/// The tagged "open an account" link shown to people who have no TradeSmart account yet. Every place that shows it (the
/// package README, the repository README, the getting-started page, the public repository's API access page, the
/// package's project URL and the login command) uses this URL, so the tags stay identical; a test pins each place. It
/// never appears in an exception message or a log line.
/// </summary>
internal static class SignupLink
{
    private const string Base = "https://signup.tradesmartonline.in/";

    /// <summary>The places the link is shown; each gets its own <c>utm_content</c> tag.</summary>
    public static IReadOnlySet<string> Places { get; } =
        new HashSet<string>(
            ["registry", "readme", "getting_started", "registry_sidebar", "cli", "api_access"], StringComparer.Ordinal);

    /// <summary>The signup URL tagged with this SDK and the place it is shown.</summary>
    /// <param name="place">One of <see cref="Places"/>.</param>
    /// <returns>The URL.</returns>
    /// <exception cref="ArgumentException"><paramref name="place"/> is not one of <see cref="Places"/>.</exception>
    public static string Url(string place) =>
        Places.Contains(place)
            ? Base + "?utm_source=DotNetSDK&utm_medium=Organic&utm_campaign=SDK_Open_Demat&utm_content=" + place
                + "&channel=Organic&platform=web"
            : throw new ArgumentException("unknown signup link place: " + place, nameof(place));
}
