using System.Globalization;
using System.Net;
using System.Net.Sockets;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Cli;

/// <summary>
/// The <c>login</c> command (contract §6.6-6.7) and the helpers <c>logout</c> shares: the token file in use, the
/// saved-keys refusals, the reasons and the shell hints. It never prints the access token, the secret key, the checksum
/// or the login code.
/// </summary>
internal static class Login
{
    private const string AppKeyEnv = "TRADESMART_APP_KEY";
    private const string SecretKeyEnv = "TRADESMART_SECRET_KEY";
    private const string ClientIdEnv = "TRADESMART_CLIENT_ID";

    /// <summary>PowerShell also treats the typographic quotes as quote characters.</summary>
    private const string PsSingleQuotes = "'‘’‚‛";

    private const string PsDoubleQuotes = "\"“”„";

    /// <summary>Where a key came from: a saved key is not saved again, an environment key never.</summary>
    private enum Source
    {
        Saved,
        Typed,
        Environment,
    }

    /// <summary>Runs <c>login</c>.</summary>
    /// <param name="io">The surroundings.</param>
    /// <param name="args">The parsed command line.</param>
    /// <returns>The exit code.</returns>
    /// <exception cref="OperationCanceledException">The user interrupted.</exception>
    public static int Run(CliIo io, CliArgs args)
    {
        string path;
        try
        {
            path = TokenFilePath(io, args.TokenFile);
        }
        catch (CliUsageException e)
        {
            io.Error.WriteLine(e.Message);
            return Cli.ExitUsage;
        }

        string keysPath = KeyFile.PathFor(path);
        string forget = ForgetCommand(io, path);
        string? problem = OtherEnvironmentKeys(keysPath);
        if (problem is not null)
        {
            io.Error.WriteLine("Cannot use the saved keys: " + problem);
            return Cli.ExitUsage;
        }

        // A newcomer may have no account yet; a returning user (a saved token or keys) is not told.
        bool firstLogin = !Exists(path) && !Exists(keysPath);
        string clientId;
        Keys keys;
        try
        {
            clientId = ClientIdSetting(io, args.ClientId, firstLogin);
            keys = ResolveKeys(io, clientId, keysPath, args.AppKey, forget);
        }
        catch (CliUsageException e)
        {
            io.Error.WriteLine(e.Message);
            return Cli.ExitUsage;
        }

        if (keys.AnySaved)
        {
            io.Out.WriteLine("Using the " + SavedWhat(keys) + " saved for " + clientId + " in " + keysPath + ".");
        }

        AccessToken token;
        using (TradeSmart client = io.CreateClient(
            clientId, new TradeSmartOptions { AppKey = keys.AppKey, SecretKey = keys.SecretKey }))
        {
            Uri url;
            try
            {
                url = new Uri(client.LoginUrl());
            }
            catch (ConfigurationException e) // its message never holds a key
            {
                io.Error.WriteLine(e.Message);
                return Cli.ExitUsage;
            }

            string? code = ReceiveCode(io, url, args);
            if (code is null)
            {
                io.Error.WriteLine("No authorisation code received; run `" + Cli.Prog + " login` again.");
                SavedKeysHint(io, keys, clientId, keysPath, forget);
                return Cli.ExitFailed;
            }

            try
            {
                // Never retried: the code is single-use.
                token = client.GenerateSession(code, io.Cancellation);
            }
            catch (ConfigurationException e) // nothing was sent (a key that is not valid text, say): exit 2
            {
                io.Error.WriteLine(e.Message);
                return Cli.ExitUsage;
            }
            catch (TradeSmartException e) // SDK messages never contain secrets
            {
                io.Error.WriteLine("Login failed: " + e.Message);
                SavedKeysHint(io, keys, clientId, keysPath, forget);
                return Cli.ExitFailed;
            }
        }

        // TradeSmart defines no OAuth state: any local process or page can deliver a code to the callback, so only
        // keep a token issued to the account the user asked for.
        foreach (string? account in (string?[])[token.UserId, token.AccountId])
        {
            if (!string.IsNullOrEmpty(account) && Fold(account) != Fold(clientId))
            {
                io.Error.WriteLine(
                    "This login belongs to account " + account + ", not " + clientId + " - nothing was saved.");
                return Cli.ExitFailed;
            }
        }

        clientId = FirstNonEmpty(token.UserId, token.AccountId, clientId); // the server's spelling
        var login = new StoredLogin(
            clientId, token.Value, token.IssuedAt.ToOffset(Expiry.Ist), token.ExpiresAt.ToOffset(Expiry.Ist));
        lock (io.SaveLock) // the temp file holds the token: an interrupt waits for the write
        {
            try
            {
                TokenFile.Write(path, login, io.Platform, folderCheck: io.FolderCheck);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                io.Error.WriteLine(
                    "Logged in, but the token could not be saved to " + path + " (" + Reason(e, path)
                    + "). Choose another file with --token-file PATH and run `" + Cli.Prog
                    + " login` again (the login code is single-use).");
                return Cli.ExitFailed;
            }
        }

        string user = string.IsNullOrEmpty(token.Uname) ? clientId : token.Uname;
        io.Out.WriteLine("Logged in as " + user + " (" + FirstNonEmpty(token.UserId, null, clientId) + ").");
        io.Out.WriteLine(
            "The token is valid until "
            + token.ExpiresAt.ToOffset(Expiry.Ist).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            + " IST (TradeSmart tokens expire daily at 06:00 IST).");
        string logout = Cli.Prog + " logout";
        string note = string.Empty;
        if (IsDefaultTokenFile(io, path))
        {
            io.Out.WriteLine("Saved to " + path + "; TradeSmart.FromEnv() uses it.");
        }
        else
        {
            io.Out.WriteLine(
                "Saved to " + path + ". For TradeSmart.FromEnv() to use this file, set " + TokenFile.EnvVar
                + " in the environment of your scripts:");
            foreach (string line in EnvHints(path, io.Platform))
            {
                io.Out.WriteLine("  " + line);
            }

            logout += " --token-file " + CommandArg(path, io.Platform);
            note = PowerShellOnly(path, io.Platform) ? " (PowerShell)" : string.Empty;
        }

        io.Out.WriteLine("Remove the saved login with `" + logout + "`" + note + ".");
        if (!args.NoSaveKeys)
        {
            RememberKeys(io, keys, clientId, keysPath, forget);
        }

        return Cli.ExitOk;
    }

    // ---- the code -----------------------------------------------------------------------------------------

    private static string? PasteCode(CliIo io)
    {
        io.Out.WriteLine("Paste the `code` from the address bar after logging in (or the whole URL) and press Enter.");
        string? pasted = io.Prompt("code or URL: ", echo: true);
        return pasted is null ? null : CallbackServer.ExtractCode(pasted);
    }

    /// <summary>The authorisation code: browser and local callback first, then a pasted code or URL.</summary>
    private static string? ReceiveCode(CliIo io, Uri url, CliArgs args)
    {
        string port = args.Port.ToString(CultureInfo.InvariantCulture);
        string host = args.ListenHost;
        if (args.NoBrowser)
        {
            io.Out.WriteLine("Open this URL in a browser and log in:");
            io.Out.WriteLine(url.AbsoluteUri);
            return PasteCode(io);
        }

        if (!CliArgs.IsLoopback(host))
        {
            io.Error.WriteLine(
                "Warning: listening on " + host + ":" + port + ". Anyone who can reach that address can deliver a"
                + " login code; use --listen-host only inside a container whose port is published to 127.0.0.1 (for"
                + " example -p 127.0.0.1:" + port + ":" + port + "). The account check still refuses a token issued"
                + " to another account.");
        }

        CallbackServer? server = null;
        try
        {
            server = io.StartCallbackServer(IPAddress.Parse(host), args.Port);
        }
        catch (SocketException e)
        {
            io.Error.WriteLine(
                "Cannot listen on " + host + ":" + port + " (" + Reason(e, null) + "); paste the code instead.");
        }

        try
        {
            if (io.OpenBrowser(url))
            {
                io.Out.WriteLine("Your browser shows the TradeSmart login page; log in there.");
            }
            else if (server is not null)
            {
                io.Out.WriteLine(
                    "Open this URL in your browser and log in; this window continues by itself after the redirect.");
                io.Out.WriteLine(url.AbsoluteUri);
            }
            else
            {
                io.Out.WriteLine("Open this URL in a browser and log in:");
                io.Out.WriteLine(url.AbsoluteUri);
            }

            if (server is not null)
            {
                long seconds = (long)Math.Round(io.CallbackTimeout.TotalSeconds, MidpointRounding.AwayFromZero);
                io.Out.WriteLine(
                    "Waiting up to " + seconds.ToString(CultureInfo.InvariantCulture) + " s for the redirect to http://"
                    + CliArgs.Loopback + ":" + port + CallbackServer.CallbackPath + " ...");
                string? code = server.WaitForCode(io.CallbackTimeout, io.Cancellation);
                if (code is not null)
                {
                    return code;
                }

                io.Error.WriteLine(
                    "No redirect received in time. If no browser opened, run `" + Cli.Prog + " login --no-browser`.");
            }
        }
        finally
        {
            server?.Dispose();
        }

        return PasteCode(io);
    }

    // ---- settings and keys --------------------------------------------------------------------------------

    /// <summary>The App Key and Secret key of one login and where each came from (never shown).</summary>
    private sealed record Keys(string AppKey, string SecretKey, Source AppKeySource, Source SecretKeySource)
    {
        public bool AnySaved => AppKeySource == Source.Saved || SecretKeySource == Source.Saved;

        public override string ToString() =>
            "Keys { AppKey = ***, SecretKey = ***, Sources = " + AppKeySource + "," + SecretKeySource + " }";
    }

    /// <summary>An environment value; only an empty one counts as unset (as the other SDKs' commands read it).</summary>
    private static string? EnvValue(CliIo io, string name)
    {
        string? value = io.Environment.Get(name);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string ClientIdSetting(CliIo io, string? option, bool firstLogin)
    {
        string? value = option ?? EnvValue(io, ClientIdEnv);
        if (value is null)
        {
            if (firstLogin)
            {
                io.Out.WriteLine("No TradeSmart account yet? Open one at " + SignupLink.Url("cli"));
            }

            value = io.Prompt("Client id: ", echo: true)
                ?? throw new CliUsageException("No client id given: pass --client-id or set " + ClientIdEnv + ".");
        }

        value = Whitespace.Strip(value);
        return value.Length > 0 ? value : throw new CliUsageException("The client id must not be empty.");
    }

    /// <summary>
    /// App Key and Secret key from, in order: the option / environment, the saved entry, a prompt. The saved-keys file
    /// is read only when a key is still missing; an unusable file is a usage error (its content is never shown).
    /// </summary>
    private static Keys ResolveKeys(CliIo io, string clientId, string keysPath, string? appKeyOption, string forget)
    {
        string? appKey = appKeyOption;
        Source appSource = Source.Typed;
        if (appKey is null)
        {
            appKey = EnvValue(io, AppKeyEnv);
            appSource = Source.Environment;
        }

        string? secretKey = EnvValue(io, SecretKeyEnv);
        Source secretSource = Source.Environment;
        if (appKey is null || secretKey is null)
        {
            SavedKeys? saved;
            try
            {
                saved = KeyFile.Read(keysPath, clientId, io.Platform);
            }
            catch (KeyFileException e)
            {
                throw new CliUsageException(
                    "Cannot log in with saved keys: " + e.Message + ". Remove that file with `" + forget
                    + "` (it removes every saved key there and the saved login), or set " + AppKeyEnv + " and "
                    + SecretKeyEnv + ".");
            }

            if (appKey is null && saved?.AppKey is { } savedApp)
            {
                appKey = savedApp;
                appSource = Source.Saved;
            }

            if (secretKey is null && saved?.SecretKey is { } savedSecret)
            {
                secretKey = savedSecret.Reveal();
                secretSource = Source.Saved;
            }
        }

        if (appKey is null)
        {
            appKey = io.Prompt("App key: ", echo: false)
                ?? throw new CliUsageException("No app key given: pass --app-key or set " + AppKeyEnv + ".");
            appSource = Source.Typed;
        }

        if (secretKey is null)
        {
            secretKey = io.Prompt("Secret key: ", echo: false)
                ?? throw new CliUsageException("No secret key given: set " + SecretKeyEnv + ".");
            secretSource = Source.Typed;
        }

        appKey = Whitespace.Strip(appKey);
        secretKey = Whitespace.Strip(secretKey);
        if (appKey.Length == 0)
        {
            throw new CliUsageException("The app key must not be empty.");
        }

        if (secretKey.Length == 0)
        {
            throw new CliUsageException("The secret key must not be empty.");
        }

        return new Keys(appKey, secretKey, appSource, secretSource);
    }

    private static string SavedWhat(Keys keys) => string.Join(
        " and ",
        new[] { keys.AppKeySource == Source.Saved ? "App Key" : null, keys.SecretKeySource == Source.Saved ? "Secret key" : null }
            .OfType<string>());

    /// <summary>After a failed login: the saved keys may be wrong; say how to forget them (no loop).</summary>
    private static void SavedKeysHint(CliIo io, Keys keys, string clientId, string keysPath, string forget)
    {
        if (!keys.AnySaved)
        {
            return;
        }

        io.Error.WriteLine(
            "The keys saved for " + clientId + " in " + keysPath + " were used. If they are wrong or were changed on"
            + " the API Dashboard, forget them with `" + forget + " --client-id " + QuotedArg(clientId, io.Platform)
            + "` and log in again.");
    }

    /// <summary>Saves the typed keys (never ones from the environment) after a successful login.</summary>
    private static void RememberKeys(CliIo io, Keys keys, string clientId, string keysPath, string forget)
    {
        string? appKey = keys.AppKeySource == Source.Typed ? keys.AppKey : null;
        string? secretKey = keys.SecretKeySource == Source.Typed ? keys.SecretKey : null;
        if (appKey is null && secretKey is null)
        {
            return;
        }

        lock (io.SaveLock) // the temp file holds the keys: an interrupt waits for the write
        {
            try
            {
                KeyFile.Save(keysPath, clientId, appKey, secretKey, io.Platform, folderCheck: io.FolderCheck);
            }
            catch (KeyFileException e) // its message names the file
            {
                io.Error.WriteLine("The keys could not be saved: " + e.Message + "; the next login asks for them again.");
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                string reason = e is ArgumentException ? "not valid text" : Reason(e, keysPath);
                io.Error.WriteLine(
                    "The keys could not be saved to " + keysPath + " (" + reason + "); the next login asks for them"
                    + " again.");
                return;
            }
        }

        string what = string.Join(
            " and ", new[] { appKey is null ? null : "App Key", secretKey is null ? null : "Secret key" }.OfType<string>());
        io.Out.WriteLine(
            "Saved the " + what + " for " + clientId + " to " + keysPath
            + " (readable only by you, not encrypted); the next login uses them.");
        io.Out.WriteLine("Forget them with `" + forget + " --client-id " + QuotedArg(clientId, io.Platform) + "`.");
    }

    // ---- paths --------------------------------------------------------------------------------------------

    /// <summary>
    /// The token file in use: <c>--token-file</c> (<c>~</c> expanded, made absolute, a link kept as given), else
    /// <c>TRADESMART_TOKEN_FILE</c>, else the per-user default.
    /// </summary>
    /// <param name="io">The surroundings.</param>
    /// <param name="option"><c>--token-file</c>, or <see langword="null"/>.</param>
    /// <returns>The absolute path.</returns>
    /// <exception cref="CliUsageException">The path is not valid, or the home folder is unknown.</exception>
    public static string TokenFilePath(CliIo io, string? option)
    {
        try
        {
            return string.IsNullOrEmpty(option)
                ? TokenFile.ResolvePath(io.Environment)
                : TokenFile.ResolvePath(new TokenFileOption(io.Environment, option));
        }
        catch (ConfigurationException e)
        {
            throw new CliUsageException(
                !string.IsNullOrEmpty(option) && e.Message.StartsWith(TokenFile.EnvVar + " is not a valid path", StringComparison.Ordinal)
                    ? "--token-file is not a valid path; give the token file's path"
                    : e.Message);
        }
    }

    /// <summary><c>&lt;prog&gt; logout --forget-keys</c>, naming <paramref name="path"/> when it is not the default file.</summary>
    /// <param name="io">The surroundings.</param>
    /// <param name="path">The token file in use.</param>
    /// <returns>The command.</returns>
    public static string ForgetCommand(CliIo io, string path) =>
        Cli.Prog + " logout" + (IsDefaultTokenFile(io, path) ? string.Empty : " --token-file " + CommandArg(path, io.Platform))
        + " --forget-keys";

    /// <summary>
    /// Why the keys file is refused: a link (links followed) to another environment's keys file
    /// <c>&lt;env&gt;-credentials.json</c>, which this command must never read or rewrite; else <see langword="null"/>.
    /// </summary>
    /// <param name="keysPath">The saved-keys file.</param>
    /// <returns>The problem, or <see langword="null"/>.</returns>
    public static string? OtherEnvironmentKeys(string keysPath)
    {
        string name = Path.GetFileName(RealPath(keysPath));
        string folded = Fold(name);
        return folded != KeyFile.FileName && folded.EndsWith("-" + KeyFile.FileName, StringComparison.Ordinal)
            ? keysPath + " is a link to another environment's saved keys (" + name
                + "); remove the link (each environment keeps its own keys)."
            : null;
    }

    /// <summary>An operating-system error in words, never the exception's message (it can carry a path).</summary>
    /// <param name="error">The error.</param>
    /// <param name="path">The file the operation was on, or <see langword="null"/>.</param>
    /// <returns>The reason.</returns>
    public static string Reason(Exception error, string? path)
    {
        if (path is not null && Directory.Exists(path))
        {
            return "is a folder, not a file";
        }

        return error switch
        {
            SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => "address already in use",
            SocketException { SocketErrorCode: SocketError.AccessDenied } => "permission denied",
            SocketException { SocketErrorCode: SocketError.AddressNotAvailable } => "cannot assign requested address",
            SocketException socket => socket.SocketErrorCode.ToString(),
            UnauthorizedAccessException => "permission denied",
            FileNotFoundException or DirectoryNotFoundException => "no such file or directory",
            PathTooLongException => "file name too long",
            _ => error.GetType().Name,
        };
    }

    /// <summary>
    /// Links followed as far as they go, in every component of the path (as Python's <c>os.path.realpath</c>), also to
    /// a target that does not exist (yet). A link's relative target is read from the link's real folder, and its
    /// <c>..</c> parts step out of the folder resolved so far, as the system opens it: a folder link followed by
    /// <c>..</c> names the real folder's parent, never the link's. At most 40 links are followed.
    /// </summary>
    private static string RealPath(string path)
    {
        string full = Path.GetFullPath(path);
        string resolved = Path.GetPathRoot(full) ?? string.Empty;
        var pending = new Stack<string>(Components(full[resolved.Length..]).Reverse());
        int hops = 0;
        while (pending.Count > 0)
        {
            string part = pending.Pop();
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                resolved = Path.GetDirectoryName(resolved) ?? resolved; // the root's parent is the root
                continue;
            }

            string next = Path.Join(resolved, part);
            string? target = hops < 40 ? LinkTarget(next) : null;
            if (target is null)
            {
                resolved = next;
                continue;
            }

            hops++;
            if (Path.IsPathRooted(target))
            {
                // From the target's root (a drive-relative "\x" on Windows takes the current drive); its own ".." parts
                // are walked like any other, never collapsed as text.
                resolved = Path.GetPathRoot(Path.GetFullPath(target, resolved)) ?? resolved;
                target = target[(Path.GetPathRoot(target) ?? string.Empty).Length..];
            }

            foreach (string piece in Components(target).Reverse())
            {
                pending.Push(piece);
            }
        }

        return resolved;
    }

    /// <summary>A path's parts, split at either separator the platform accepts.</summary>
    private static string[] Components(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The link's target as stored, or <see langword="null"/> when <paramref name="path"/> is not a link.</summary>
    private static string? LinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Whether <paramref name="path"/> is the file <c>TradeSmart.FromEnv()</c> reads.</summary>
    private static bool IsDefaultTokenFile(CliIo io, string path)
    {
        try
        {
            return string.Equals(
                TokenFile.ResolvePath(io.Environment),
                path,
                io.Platform == Platform.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (ConfigurationException)
        {
            return false;
        }
    }

    /// <summary>The environment with <c>TRADESMART_TOKEN_FILE</c> replaced by the <c>--token-file</c> option.</summary>
    private sealed class TokenFileOption(IEnvironment inner, string value) : IEnvironment
    {
        public string HomeFolder => inner.HomeFolder;

        public Platform Platform => inner.Platform;

        public string CurrentDirectory => inner.CurrentDirectory;

        public string? Get(string name) =>
            string.Equals(
                name,
                TokenFile.EnvVar,
                inner.Platform == Platform.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? value
                : inner.Get(name);
    }

    // ---- text ---------------------------------------------------------------------------------------------

    /// <summary>Close to Python's <c>str.casefold()</c>.</summary>
    private static string Fold(string text) => text.ToUpperInvariant().ToLowerInvariant();

    private static string FirstNonEmpty(string? first, string? second, string fallback) =>
        !string.IsNullOrEmpty(first) ? first : !string.IsNullOrEmpty(second) ? second : fallback;

    private static string PosixQuote(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string PowerShellQuote(string text)
    {
        string quoted = text;
        foreach (char quote in PsSingleQuotes)
        {
            quoted = quoted.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal);
        }

        return "'" + quoted + "'";
    }

    /// <summary>Whether <paramref name="text"/> survives double quotes in cmd.exe (<c>%</c> always expands there).</summary>
    private static bool CmdSafe(string text) =>
        !text.Contains('%', StringComparison.Ordinal) && !text.Contains('"', StringComparison.Ordinal);

    /// <summary>The commands setting <c>TRADESMART_TOKEN_FILE</c> for each shell of <paramref name="platform"/>.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="platform">The platform.</param>
    /// <returns>One line per shell.</returns>
    public static IReadOnlyList<string> EnvHints(string path, Platform platform)
    {
        if (platform != Platform.Windows)
        {
            return ["export " + TokenFile.EnvVar + "=" + PosixQuote(path)];
        }

        string cmd = CmdSafe(path)
            ? "set \"" + TokenFile.EnvVar + "=" + path + "\""
            : "(this path cannot be quoted safely for cmd; use PowerShell)";
        return ["PowerShell: $env:" + TokenFile.EnvVar + " = " + PowerShellQuote(path), "cmd:        " + cmd];
    }

    /// <summary>
    /// Whether <paramref name="path"/> can be quoted for PowerShell only (Windows; it holds a character cmd or
    /// PowerShell expands inside double quotes, or a quote).
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="platform">The platform.</param>
    /// <returns>Whether <see cref="CommandArg"/> is PowerShell-only.</returns>
    public static bool PowerShellOnly(string path, Platform platform) =>
        platform == Platform.Windows && (!CmdSafe(path) || path.AsSpan().IndexOfAny("$`" + PsDoubleQuotes) >= 0);

    /// <summary><paramref name="path"/> quoted as one command-line argument for <paramref name="platform"/>.</summary>
    /// <param name="path">The path.</param>
    /// <param name="platform">The platform.</param>
    /// <returns>The quoted argument.</returns>
    public static string CommandArg(string path, Platform platform)
    {
        if (platform != Platform.Windows)
        {
            return PosixQuote(path);
        }

        return PowerShellOnly(path, platform) ? PowerShellQuote(path) : "\"" + path + "\"";
    }

    /// <summary>
    /// <paramref name="text"/> as one command-line argument: as is when plain (ASCII letters, digits, <c>-_.</c>), else
    /// quoted for <paramref name="platform"/>.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="platform">The platform.</param>
    /// <returns>The argument.</returns>
    public static string QuotedArg(string text, Platform platform) =>
        text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? text
            : CommandArg(text, platform);
}
