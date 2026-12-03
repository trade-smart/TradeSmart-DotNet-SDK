using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Instruments;

/// <summary>
/// Where a script master is saved (contract §8.1): <c>&lt;folder&gt;/&lt;EXCH&gt;_symbols.txt</c>, the
/// folder being <c>DestDir</c> when given, else <see cref="ClientConfig.InstrumentsDir"/>, else the user cache folder:
/// <c>%LOCALAPPDATA%\tradesmart\Cache</c> (fallback <c>~\AppData\Local\tradesmart\Cache</c>) on Windows,
/// <c>$XDG_CACHE_HOME/tradesmart</c> (an absolute value only; fallback <c>~/.cache/tradesmart</c>) elsewhere, the same
/// as the JavaScript and Java SDKs, so the files are shared across SDKs. A leading <c>~</c> (alone, or followed by a
/// separator) in <c>DestDir</c> or <c>InstrumentsDir</c> is the home folder; a relative folder is made absolute against
/// <see cref="IEnvironment.CurrentDirectory"/>. Every variable comes from the injected <see cref="IEnvironment"/>, so
/// the rules of either platform are tested on any host.
/// </summary>
internal static class CacheFolder
{
    private const string DirName = "tradesmart";

    /// <summary>The script-master file of <paramref name="code"/>.</summary>
    /// <param name="code">The exchange code, already checked (such as <c>NSE</c>).</param>
    /// <param name="destDir">The caller's folder, or <see langword="null"/>.</param>
    /// <param name="config">The configuration (<see cref="ClientConfig.InstrumentsDir"/>).</param>
    /// <param name="env">The environment.</param>
    /// <returns>The absolute path of <c>&lt;EXCH&gt;_symbols.txt</c>.</returns>
    /// <exception cref="ConfigurationException">The home folder is needed and unknown.</exception>
    public static string Target(string code, string? destDir, ClientConfig config, IEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(env);
        string folder = destDir is not null ? ExpandUser(destDir, env)
            : config.InstrumentsDir is { } configured ? ExpandUser(configured, env)
            : Resolve(env);
        return Path.GetFullPath(Path.Join(folder, code + "_symbols.txt"), env.CurrentDirectory);
    }

    /// <summary>The user cache folder for script masters.</summary>
    /// <param name="env">The environment.</param>
    /// <returns>The absolute folder.</returns>
    /// <exception cref="ConfigurationException">
    /// The home folder is needed and unknown, or a variable holds a path the file system refuses (the message names the
    /// variable, never its value).
    /// </exception>
    public static string Resolve(IEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        try
        {
            if (env.Platform == Platform.Windows)
            {
                string? local = ProcessEnvironment.Value(env.Get, "LOCALAPPDATA");
                string baseFolder = local is not null
                    ? LocalSeparators(local, env.Platform)
                    : Path.Join(Home(env), "AppData", "Local");
                return Path.GetFullPath(Path.Join(baseFolder, DirName, "Cache"), env.CurrentDirectory);
            }

            string? xdg = ProcessEnvironment.Value(env.Get, "XDG_CACHE_HOME");
            string cacheBase = xdg is not null && xdg.StartsWith('/') ? xdg : Path.Join(Home(env), ".cache");
            return Path.GetFullPath(Path.Join(cacheBase, DirName), env.CurrentDirectory);
        }
        catch (ArgumentException)
        {
            throw new ConfigurationException(
                "the script master's cache folder ("
                + (env.Platform == Platform.Windows ? "LOCALAPPDATA" : "XDG_CACHE_HOME")
                + " or the home folder) is not a valid path; fix it, or set instruments_dir");
        }
    }

    /// <summary><paramref name="folder"/> with a leading <c>~</c> (alone or before a separator) as the home folder.</summary>
    private static string ExpandUser(string folder, IEnvironment env)
    {
        string text = LocalSeparators(folder, env.Platform);
        if (text == "~")
        {
            return Home(env);
        }

        return text.StartsWith("~/", StringComparison.Ordinal)
            || text.StartsWith("~" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Path.Join(Home(env), text.AsSpan(2))
            : text;
    }

    /// <summary>The home folder; a <see cref="ConfigurationException"/> naming its variable when it is unknown.</summary>
    private static string Home(IEnvironment env)
    {
        string home = Whitespace.Strip(env.HomeFolder);
        if (home.Length == 0)
        {
            string variable = env.Platform == Platform.Windows ? "USERPROFILE" : "HOME";
            throw new ConfigurationException(
                "cannot find the home folder for the script master: " + variable
                + " is not set; set it, or set instruments_dir");
        }

        return LocalSeparators(home, env.Platform);
    }

    /// <summary>
    /// A Windows path with this host's separator, so the Windows rules also run (in tests) on a host whose separator is
    /// <c>/</c>. A no-op on Windows itself and for <see cref="Platform.Posix"/>.
    /// </summary>
    private static string LocalSeparators(string text, Platform platform) =>
        platform == Platform.Windows && Path.DirectorySeparatorChar != '\\'
            ? text.Replace('\\', Path.DirectorySeparatorChar)
            : text;
}
