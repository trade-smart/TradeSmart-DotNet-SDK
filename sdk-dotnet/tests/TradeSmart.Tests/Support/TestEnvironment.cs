using System.Collections;
using System.Collections.Immutable;
using TradeSmartOnline.Sdk.Core.Auth;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// An isolated environment for one test class: a fresh temp folder holding the token file folder, every home and
/// app-data folder and a current folder, and an immutable copy of the process environment with those variables
/// pointed inside it and every other <c>TRADESMART_*</c> variable dropped. A saved login on the machine can never leak
/// into a test.
/// </summary>
/// <remarks>
/// Names are looked up as the injected <see cref="Platform"/> does: case-insensitively for
/// <see cref="Platform.Windows"/> (as Windows itself does), case-sensitively for <see cref="Platform.Posix"/>.
/// </remarks>
internal sealed class TestEnvironment : IEnvironment, IDisposable
{
    private static readonly string[] Folders =
        ["HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "XDG_CONFIG_HOME", "XDG_CACHE_HOME"];

    private TestEnvironment(string root, ImmutableDictionary<string, string> variables, Platform platform, string cwd)
    {
        Root = root;
        Variables = variables;
        Platform = platform;
        CurrentDirectory = cwd;
    }

    /// <summary>The temp folder that holds everything this environment points at.</summary>
    public string Root { get; }

    /// <summary>The environment variables, by name (case-insensitive for Windows, else case-sensitive).</summary>
    public ImmutableDictionary<string, string> Variables { get; }

    /// <inheritdoc/>
    public Platform Platform { get; }

    /// <inheritdoc/>
    public string CurrentDirectory { get; }

    /// <inheritdoc/>
    public string HomeFolder => ProcessEnvironment.HomeFrom(Get, Platform);

    public static TestEnvironment Create() => Create(null);

    /// <summary>
    /// Creates an environment, then applies <paramref name="source"/>: a value sets the variable, <see langword="null"/>
    /// removes it (for example <c>["APPDATA"] = null</c>). Any <c>TRADESMART_*</c> value may be injected this way.
    /// </summary>
    /// <param name="source">Variables to set or remove after the defaults; <see langword="null"/> for none.</param>
    /// <param name="platform">The platform whose rules apply; the host's by default.</param>
    public static TestEnvironment Create(IReadOnlyDictionary<string, string?>? source, Platform? platform = null) =>
        CreateFrom(Environment.GetEnvironmentVariables(), source, platform);

    /// <summary>
    /// <see cref="Create(IReadOnlyDictionary{string, string?}?, Platform?)"/> on <paramref name="host"/> instead of the
    /// process environment (a test of the isolation itself injects a host with <c>TRADESMART_*</c> variables).
    /// </summary>
    /// <param name="host">The variables to start from.</param>
    /// <param name="source">Variables to set or remove after the defaults; <see langword="null"/> for none.</param>
    /// <param name="platform">The platform whose rules apply; the host's by default.</param>
    public static TestEnvironment CreateFrom(IDictionary host, IReadOnlyDictionary<string, string?>? source, Platform? platform = null)
    {
        Platform chosen = platform ?? ProcessEnvironment.CurrentPlatform;
        string root = Path.Combine(Path.GetTempPath(), "tradesmart-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        StringComparer names = chosen == Platform.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        ImmutableDictionary<string, string>.Builder variables = ImmutableDictionary.CreateBuilder<string, string>(names);
        foreach (DictionaryEntry entry in host)
        {
            string name = (string)entry.Key;
            if (!name.StartsWith("TRADESMART_", StringComparison.OrdinalIgnoreCase) && entry.Value is string value)
            {
                variables[name] = value;
            }
        }

        // The home and app-data variables of either platform are dropped first, so a host variable with another
        // letter case (Windows) cannot survive next to the temp one.
        foreach (string name in Folders)
        {
            variables.Remove(name);
            variables[name] = Directory.CreateDirectory(Path.Combine(root, name.ToLowerInvariant())).FullName;
        }

        foreach (string name in (string[])["HOMEDRIVE", "HOMEPATH"])
        {
            variables.Remove(name);
        }

        string tokenFolder = Directory.CreateDirectory(Path.Combine(root, "login")).FullName;
        variables["TRADESMART_TOKEN_FILE"] = Path.Combine(tokenFolder, "token.json");
        string cwd = Directory.CreateDirectory(Path.Combine(root, "cwd")).FullName;

        foreach ((string name, string? value) in source ?? ImmutableDictionary<string, string?>.Empty)
        {
            variables.Remove(name);
            if (value is not null)
            {
                variables[name] = value;
            }
        }

        return new TestEnvironment(root, variables.ToImmutable(), chosen, cwd);
    }

    /// <summary>The value of a variable, or <see langword="null"/> when it is not set.</summary>
    public string? Get(string name) => Variables.GetValueOrDefault(name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Already gone.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: a file still open or read-only (Windows) leaves a temp folder behind, never a failed test.
        }
    }
}
