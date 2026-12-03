using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>
/// Opens the login page in the user's browser with the system's own launcher: the shell on Windows
/// (<c>UseShellExecute</c>), <c>open</c> on macOS and <c>xdg-open</c> elsewhere. The URL is handed over as one argument,
/// never inside a shell string, and only <c>http</c> and <c>https</c> URLs are opened.
/// </summary>
internal static class BrowserOpener
{
    /// <summary>How long a launcher may take to report a failure before it counts as started.</summary>
    private static readonly TimeSpan LaunchWait = TimeSpan.FromSeconds(3);

    /// <summary>The launcher families.</summary>
    public enum Launcher
    {
        /// <summary>Windows: the shell opens the URL.</summary>
        Windows,

        /// <summary>macOS: <c>open</c>.</summary>
        MacOS,

        /// <summary>Linux and the rest: <c>xdg-open</c>.</summary>
        Other,
    }

    /// <summary>This process's launcher family.</summary>
    public static Launcher Current =>
        OperatingSystem.IsWindows() ? Launcher.Windows : OperatingSystem.IsMacOS() ? Launcher.MacOS : Launcher.Other;

    /// <summary>How <paramref name="url"/> is opened on <paramref name="system"/>.</summary>
    /// <param name="url">The page.</param>
    /// <param name="system">The launcher family.</param>
    /// <returns>The process to start, or <see langword="null"/> for a URL that is not <c>http</c> or <c>https</c>.</returns>
    public static ProcessStartInfo? StartInfo(Uri url, Launcher system)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        if (system == Launcher.Windows)
        {
            return new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true };
        }

        var info = new ProcessStartInfo(system == Launcher.MacOS ? "open" : "xdg-open")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add(url.AbsoluteUri);
        return info;
    }

    /// <summary>Launches the browser on <paramref name="url"/>.</summary>
    /// <param name="url">The page.</param>
    /// <returns>Whether a launcher started (and did not fail at once); not whether the page loaded.</returns>
    public static bool Open(Uri url)
    {
        ProcessStartInfo? info = StartInfo(url, Current);
        if (info is null)
        {
            return false;
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return !info.RedirectStandardOutput; // the shell handed the URL to a running program
            }

            if (!info.RedirectStandardOutput)
            {
                return true;
            }

            // Nothing is read from the launcher, and nothing it prints reaches the terminal.
            process.StandardInput.Close();
            process.OutputDataReceived += static (_, _) => { };
            process.ErrorDataReceived += static (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // A launcher with no browser behind it (xdg-open on a server) fails within a moment; one that is still
            // running has handed the page to a browser.
            return !process.WaitForExit(LaunchWait) || process.ExitCode == 0;
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
