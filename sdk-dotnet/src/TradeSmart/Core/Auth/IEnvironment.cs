namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The process environment as the SDK sees it: variables, the home folder, the platform and the current folder. The
/// real one is <see cref="ProcessEnvironment"/>; tests inject their own (an empty temp folder), so a test never reads
/// or writes the machine's saved login.
/// </summary>
internal interface IEnvironment
{
    /// <summary>The home folder (<c>USERPROFILE</c> on Windows, <c>HOME</c> elsewhere), or empty when unknown.</summary>
    string HomeFolder { get; }

    /// <summary>Whose file rules apply.</summary>
    Platform Platform { get; }

    /// <summary>The current folder (absolute), against which a relative path is resolved.</summary>
    string CurrentDirectory { get; }

    /// <summary>
    /// The value of the variable <paramref name="name"/>, or <see langword="null"/> when it is not set. On Windows
    /// names are matched ignoring letter case, as Windows itself does.
    /// </summary>
    /// <param name="name">The variable's name.</param>
    /// <returns>The value as set (not trimmed).</returns>
    string? Get(string name);
}
