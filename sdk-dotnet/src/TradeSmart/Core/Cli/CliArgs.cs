using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Types;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>A command line the login command refuses (exit code 2); the message names the problem, never a value it hides.</summary>
/// <param name="message">What is wrong.</param>
internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>
/// The command line of the login command (contract §6.6), parsed without running anything. The first argument names
/// the command (<c>login</c>, <c>token-path</c>, <c>logout</c>); any other first argument means <c>login</c>. Options
/// take their value as <c>--opt VALUE</c> or <c>--opt=VALUE</c>; the last one given wins. <c>-h</c> or <c>--help</c>
/// anywhere asks for the help text.
/// </summary>
/// <param name="Command"><c>login</c>, <c>token-path</c>, <c>logout</c> or <see cref="Help"/>.</param>
/// <param name="TokenFile"><c>--token-file</c>, as given.</param>
/// <param name="ClientId"><c>--client-id</c>, as given (<c>login</c>, and <c>logout</c> with <c>--forget-keys</c>).</param>
/// <param name="AppKey"><c>--app-key</c>, as given.</param>
/// <param name="Port"><c>--port</c>, 1-65535 (default 8080).</param>
/// <param name="NoBrowser"><c>--no-browser</c>.</param>
/// <param name="ListenHost"><c>--listen-host</c>, an IPv4 literal (default <c>127.0.0.1</c>).</param>
/// <param name="NoSaveKeys"><c>--no-save-keys</c>.</param>
/// <param name="ForgetKeys"><c>--forget-keys</c>.</param>
/// <param name="Sandbox"><c>--sandbox</c>: the TradeSmart sandbox (UAT) instead of production (contract §6.8).</param>
internal sealed partial record CliArgs(
    string Command,
    string? TokenFile,
    string? ClientId,
    string? AppKey,
    int Port,
    bool NoBrowser,
    string ListenHost,
    bool NoSaveKeys,
    bool ForgetKeys,
    bool Sandbox)
{
    /// <summary>The command of <c>-h</c> / <c>--help</c>.</summary>
    public const string Help = "help";

    /// <summary>The default port of the redirect URL.</summary>
    public const int DefaultPort = 8080;

    /// <summary>The default listening address, and the host of the redirect URL.</summary>
    public const string Loopback = "127.0.0.1";

    private static readonly string[] Commands = ["login", "token-path", "logout"];

    private static readonly Dictionary<string, string[]> Valued = new(StringComparer.Ordinal)
    {
        ["login"] = ["--token-file", "--client-id", "--app-key", "--port", "--listen-host"],
        ["token-path"] = ["--token-file"],
        ["logout"] = ["--token-file", "--client-id"],
    };

    private static readonly Dictionary<string, string[]> Flags = new(StringComparer.Ordinal)
    {
        ["login"] = ["--no-browser", "--no-save-keys", "--sandbox"],
        ["token-path"] = ["--sandbox"],
        ["logout"] = ["--forget-keys", "--sandbox"],
    };

    /// <summary>Parses a command line.</summary>
    /// <param name="argv">The arguments after the program name.</param>
    /// <returns>The parsed command line (<see cref="Help"/> for <c>-h</c> / <c>--help</c>).</returns>
    /// <exception cref="CliUsageException">
    /// An unknown option, a missing value, a bad port or listening address, or a <c>logout --client-id</c> without
    /// <c>--forget-keys</c> or blank.
    /// </exception>
    public static CliArgs Parse(IReadOnlyList<string> argv)
    {
        ArgumentNullException.ThrowIfNull(argv);
        string command = "login";
        int start = 0;
        if (argv.Count > 0 && Commands.Contains(argv[0], StringComparer.Ordinal))
        {
            command = argv[0];
            start = 1;
        }

        if (argv.Contains("-h", StringComparer.Ordinal) || argv.Contains("--help", StringComparer.Ordinal))
        {
            return new CliArgs(Help, null, null, null, DefaultPort, false, Loopback, false, false, false);
        }

        string[] valued = Valued[command];
        string[] flags = Flags[command];
        string? tokenFile = null;
        string? clientId = null;
        string? appKey = null;
        string? portText = null;
        string? hostText = null;
        bool noBrowser = false;
        bool noSaveKeys = false;
        bool forgetKeys = false;
        bool sandbox = false;
        for (int i = start; i < argv.Count; i++)
        {
            string arg = argv[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg == "--")
            {
                throw new CliUsageException("unexpected argument: " + arg);
            }

            int equals = arg.IndexOf('=', StringComparison.Ordinal);
            string name = equals < 0 ? arg : arg[..equals];
            if (flags.Contains(name, StringComparer.Ordinal))
            {
                if (equals >= 0)
                {
                    throw new CliUsageException(name + " takes no value");
                }

                switch (name)
                {
                    case "--no-browser":
                        noBrowser = true;
                        break;
                    case "--sandbox":
                        sandbox = true;
                        break;
                    case "--no-save-keys":
                        noSaveKeys = true;
                        break;
                    default:
                        forgetKeys = true;
                        break;
                }

                continue;
            }

            if (!valued.Contains(name, StringComparer.Ordinal))
            {
                throw new CliUsageException("unrecognised option for " + command + ": " + name);
            }

            string value;
            if (equals >= 0)
            {
                value = arg[(equals + 1)..];
            }
            else if (i + 1 < argv.Count && !argv[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = argv[++i];
            }
            else
            {
                throw new CliUsageException(name + " needs a value");
            }

            switch (name)
            {
                case "--token-file":
                    tokenFile = value;
                    break;
                case "--client-id":
                    clientId = value;
                    break;
                case "--app-key":
                    appKey = value;
                    break;
                case "--port":
                    portText = value;
                    break;
                default:
                    hostText = value;
                    break;
            }
        }

        if (command == "logout" && clientId is not null)
        {
            if (!forgetKeys)
            {
                throw new CliUsageException(
                    "--client-id is used only with --forget-keys (logout always removes the token file)");
            }

            if (Whitespace.IsBlank(clientId))
            {
                throw new CliUsageException(
                    "--client-id must not be blank; leave it out to forget the keys of every client id");
            }
        }

        int port = portText is null ? DefaultPort : ParsePort(portText);
        string listenHost = hostText is null ? Loopback : ParseIpv4(hostText);
        return new CliArgs(command, tokenFile, clientId, appKey, port, noBrowser, listenHost, noSaveKeys, forgetKeys, sandbox);
    }

    /// <summary>The values, with the App Key masked (<c>***</c> when given, <c>null</c> when not): keys never appear in output.</summary>
    /// <returns>For example <c>CliArgs { Command = login, ..., AppKey = ***, ... }</c>.</returns>
    public override string ToString() =>
        "CliArgs { Command = " + Command + ", TokenFile = " + (TokenFile ?? "null") + ", ClientId = "
        + (ClientId ?? "null") + ", AppKey = " + (AppKey is null ? "null" : "***") + ", Port = "
        + Port.ToString(CultureInfo.InvariantCulture) + ", NoBrowser = " + (NoBrowser ? "True" : "False")
        + ", ListenHost = " + ListenHost + ", NoSaveKeys = " + (NoSaveKeys ? "True" : "False") + ", ForgetKeys = "
        + (ForgetKeys ? "True" : "False") + ", Sandbox = " + (Sandbox ? "True" : "False") + " }";

    /// <summary>Whether an IPv4 literal accepted by <c>--listen-host</c> is a loopback address (<c>127.0.0.0/8</c>).</summary>
    /// <param name="ipv4">The literal.</param>
    /// <returns>Whether it is loopback.</returns>
    public static bool IsLoopback(string ipv4) => ipv4.StartsWith("127.", StringComparison.Ordinal);

    /// <summary>The help text.</summary>
    /// <returns>The lines of <c>--help</c>.</returns>
    public static string HelpText() => string.Join(
        "\n",
        "Usage: " + Cli.Prog + " [login|token-path|logout] [options]",
        string.Empty,
        "Log in to TradeSmart and save the day's access token for TradeSmart.FromEnv().",
        "Without a command, runs `login`.",
        string.Empty,
        "Commands:",
        "  login        log in in the browser and save the access token (default)",
        "  token-path   print the token file path",
        "  logout       delete the saved token file (and, with --forget-keys, the saved keys)",
        string.Empty,
        "All commands:",
        "  --token-file PATH   token file to use instead of TRADESMART_TOKEN_FILE or the per-user default",
        "                      (TRADESMART_SANDBOX_TOKEN_FILE with --sandbox)",
        "  --sandbox           use the TradeSmart sandbox (UAT), not your live account: its login page,",
        "                      sandbox-token.json, sandbox-credentials.json and only the TRADESMART_SANDBOX_*",
        "                      variables (also selected by TRADESMART_ENVIRONMENT=sandbox)",
        string.Empty,
        "login:",
        "  --client-id ID      your TradeSmart client id (else TRADESMART_CLIENT_ID; with --sandbox",
        "                      TRADESMART_SANDBOX_CLIENT_ID)",
        "  --app-key KEY       your app's App Key; prefer TRADESMART_APP_KEY (with --sandbox",
        "                      TRADESMART_SANDBOX_APP_KEY) or the prompt",
        "                      (command-line arguments are visible to other local users)",
        "  --port PORT         local port of the redirect URL http://" + Loopback + ":PORT/callback; must",
        "                      match the Redirect URL registered with TradeSmart (default "
            + DefaultPort.ToString(CultureInfo.InvariantCulture) + ")",
        "  --listen-host IP    IPv4 address the local redirect server binds (default " + Loopback + "). In a",
        "                      container use 0.0.0.0 with the port published to the host's loopback only",
        "                      (-p 127.0.0.1:8080:8080); the redirect URL stays",
        "                      http://" + Loopback + ":PORT/callback",
        "  --no-browser        do not open a browser or listen; print the URL and ask for the code",
        "  --no-save-keys      do not save the App Key and Secret key typed at the prompt (or given with",
        "                      --app-key); keys from environment variables are never saved",
        string.Empty,
        "logout:",
        "  --forget-keys       also remove the saved App Key and Secret key: of --client-id only, or of",
        "                      every client id when --client-id is not given",
        "  --client-id ID      with --forget-keys: forget only the keys of this client id",
        string.Empty,
        "The secret key is read from TRADESMART_SECRET_KEY (TRADESMART_SANDBOX_SECRET_KEY with --sandbox), the",
        "saved keys or a prompt without echo.",
        "Exit codes: 0 success, 1 login failed or cancelled, 2 usage or configuration error.");

    private static int ParsePort(string text)
    {
        string value = Whitespace.Strip(text);
        if (!PortPattern().IsMatch(value))
        {
            throw new CliUsageException("--port: not a port number: '" + text + "'");
        }

        var number = BigInteger.Parse(value.TrimStart('+'), NumberStyles.None, CultureInfo.InvariantCulture);
        if (number <= 0 || number > 65535)
        {
            throw new CliUsageException(
                "--port: port must be 1-65535, not " + number.ToString(CultureInfo.InvariantCulture));
        }

        return (int)number;
    }

    /// <summary>An IPv4 literal, never resolved: a name is refused, not looked up.</summary>
    private static string ParseIpv4(string text)
    {
        string value = Whitespace.Strip(text);
        if (Ipv4Pattern().IsMatch(value))
        {
            return value;
        }

        string kind = value.Contains(':', StringComparison.Ordinal) ? "an IPv6 address" : "not an IPv4 address";
        throw new CliUsageException(
            "--listen-host: '" + text + "' is " + kind + "; --listen-host accepts IPv4 addresses only");
    }

    [GeneratedRegex(@"\A\+?[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PortPattern();

    [GeneratedRegex(
        @"\A(?:25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])(?:\.(?:25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])){3}\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4Pattern();
}
