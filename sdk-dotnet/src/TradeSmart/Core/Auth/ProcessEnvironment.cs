using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>This process's environment (<see cref="Environment"/>); names follow the operating system's letter-case rule.</summary>
internal sealed class ProcessEnvironment : IEnvironment
{
    /// <summary>The platform this process runs on.</summary>
    public static Platform CurrentPlatform => OperatingSystem.IsWindows() ? Platform.Windows : Platform.Posix;

    /// <inheritdoc/>
    public string HomeFolder
    {
        get
        {
            string home = HomeFrom(Get, Platform);
            return home.Length > 0 ? home : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
    }

    /// <inheritdoc/>
    public Platform Platform => CurrentPlatform;

    /// <inheritdoc/>
    public string CurrentDirectory => Environment.CurrentDirectory;

    /// <inheritdoc/>
    public string? Get(string name) => Environment.GetEnvironmentVariable(name);

    /// <summary>
    /// The home folder from variables, as Python's <c>Path.home()</c> reads it: <c>USERPROFILE</c> on Windows, else
    /// <c>HOMEDRIVE</c> + <c>HOMEPATH</c>; <c>HOME</c> elsewhere. Values are stripped; empty when none is set.
    /// </summary>
    /// <param name="get">Reads a variable.</param>
    /// <param name="platform">Whose variables apply.</param>
    /// <returns>The folder, or empty.</returns>
    public static string HomeFrom(Func<string, string?> get, Platform platform)
    {
        if (platform == Platform.Windows)
        {
            string? profile = Value(get, "USERPROFILE");
            if (profile is not null)
            {
                return profile;
            }

            string? drive = Value(get, "HOMEDRIVE");
            string? path = Value(get, "HOMEPATH");
            return drive is not null && path is not null ? drive + path : string.Empty;
        }

        return Value(get, "HOME") ?? string.Empty;
    }

    /// <summary>A variable without surrounding whitespace; <see langword="null"/> when unset or blank.</summary>
    /// <param name="get">Reads a variable.</param>
    /// <param name="name">The variable's name.</param>
    /// <returns>The stripped value, or <see langword="null"/>.</returns>
    public static string? Value(Func<string, string?> get, string name)
    {
        string? text = get(name);
        if (text is null)
        {
            return null;
        }

        string stripped = Whitespace.Strip(text);
        return stripped.Length == 0 ? null : stripped;
    }
}
