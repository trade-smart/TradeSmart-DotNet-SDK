using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Types;
using TradeSmartOnline.Sdk.Errors;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// The per-user token file shared by every TradeSmart SDK (contract §6.5, §13), so a login made with any SDK's login
/// command serves all of them.
/// </summary>
/// <remarks>
/// <para>
/// Location: <c>TRADESMART_TOKEN_FILE</c>, else <c>%APPDATA%\tradesmart\token.json</c> on Windows (fallback
/// <c>~\AppData\Roaming</c>) and <c>$XDG_CONFIG_HOME/tradesmart/token.json</c> elsewhere (fallback <c>~/.config</c>).
/// Every variable and folder comes from the injected <see cref="IEnvironment"/>.
/// </para>
/// <para>
/// Content: a JSON object with <c>client_id</c>, <c>access_token</c>, <c>issued_at</c> and <c>expires_at</c>. Written
/// atomically: on Unix a new folder is <c>0700</c> (an existing one open to others is checked when a
/// <see cref="FolderCheck"/> is given); a temp file <c>.&lt;name&gt;.&lt;random&gt;.tmp</c> is created
/// exclusively in the same folder (<c>0600</c> on Unix; on Windows with an owner-only access list, nothing inherited:
/// <see cref="OwnerOnlyFile"/>), flushed to disk and moved over the file. On Unix, reading refuses a file with any group
/// or other permission bit; on Windows reading does not check the access list. Messages name the file, never its contents.
/// </para>
/// </remarks>
internal static partial class TokenFile
{
    /// <summary>The variable that overrides the location.</summary>
    public const string EnvVar = "TRADESMART_TOKEN_FILE";

    private const string DirName = "tradesmart";
    private const string FileName = "token.json";

    /// <summary>The default file name of the sandbox login (beside the production one).</summary>
    public const string SandboxFileName = "sandbox-token.json";

    private const UnixFileMode FileMode600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode DirMode700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode GroupOrOthers =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const UnixFileMode GroupOrOthersWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    /// <summary>The longest token file or saved-keys file read; a real one is under 1 KiB.</summary>
    internal const int MaxPrivateFileBytes = 64 * 1024;

    /// <summary>The problem of an empty file, or of an entry that is not a regular file (a FIFO, a device).</summary>
    private const string EmptyOrNotRegular = "is empty or not a regular file; delete it and log in again";

    /// <summary>The problem of a file longer than <see cref="MaxPrivateFileBytes"/>.</summary>
    private const string PrivateFileTooLarge = "is too large (over 65536 bytes); delete it and log in again";

    /// <summary>The written timestamp form: seconds precision and a numeric offset with a colon (never <c>Z</c>).</summary>
    private const string WriteFormat = "yyyy-MM-dd'T'HH:mm:sszzz";

    /// <summary>How far <c>issued_at</c> may lie ahead of this computer's clock.</summary>
    private static readonly TimeSpan IssueSkew = TimeSpan.FromMinutes(5);

    /// <summary>The largest offset Python's reader accepts is just under 24 hours.</summary>
    private const int MaxOffsetMinutes = (24 * 60) - 1;

    /// <summary>The largest offset a <see cref="DateTimeOffset"/> holds.</summary>
    private const int DotNetMaxOffsetMinutes = 14 * 60;

    // ---- location ---------------------------------------------------------------------------------------

    /// <summary>
    /// Where the token file of <paramref name="environment"/> lives. Its variable (<c>TRADESMART_TOKEN_FILE</c>, or
    /// <c>TRADESMART_SANDBOX_TOKEN_FILE</c> for the sandbox; never the other's) is stripped (blank counts as unset), a
    /// leading <c>~</c> (alone, or followed by a separator) is the home folder, and a relative path is made absolute
    /// against <see cref="IEnvironment.CurrentDirectory"/>; a symbolic link is not resolved (its own path is used). On
    /// <see cref="Platform.Windows"/> a backslash is a separator on any host. Without the variable the file is
    /// <c>token.json</c>, or <c>sandbox-token.json</c> for the sandbox, in the per-user folder (the production default's
    /// folder, whatever <c>TRADESMART_TOKEN_FILE</c> says).
    /// </summary>
    /// <param name="env">The environment.</param>
    /// <param name="environment">Whose file.</param>
    /// <returns>The absolute path.</returns>
    /// <exception cref="ConfigurationException">
    /// The home folder is needed and unknown, or a variable holds a path the file system refuses (the message names
    /// the variable, never its value).
    /// </exception>
    public static string ResolvePath(IEnvironment env, TradeSmartEnvironment environment = TradeSmartEnvironment.Production)
    {
        ArgumentNullException.ThrowIfNull(env);
        Platform platform = env.Platform;
        string variable = Environments.VariablesFor(environment).TokenFile;
        string? overrideText = ProcessEnvironment.Value(env.Get, variable);
        try
        {
            if (overrideText is not null)
            {
                string text = LocalSeparators(overrideText, platform);
                string path;
                if (text == "~")
                {
                    path = Home(env, variable);
                }
                else if (text.StartsWith("~/", StringComparison.Ordinal)
                    || text.StartsWith("~" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    path = Path.Join(Home(env, variable), text.AsSpan(2));
                }
                else
                {
                    path = text;
                }

                return Path.GetFullPath(path, env.CurrentDirectory);
            }

            string folder;
            if (platform == Platform.Windows)
            {
                string? appData = ProcessEnvironment.Value(env.Get, "APPDATA");
                folder = appData is not null
                    ? LocalSeparators(appData, platform)
                    : Path.Join(Home(env, variable), "AppData", "Roaming");
            }
            else
            {
                folder = ProcessEnvironment.Value(env.Get, "XDG_CONFIG_HOME") ?? Path.Join(Home(env, variable), ".config");
            }

            return Path.GetFullPath(Path.Join(folder, DirName, FileNameOf(environment)), env.CurrentDirectory);
        }
        catch (ArgumentException)
        {
            // For example a NUL character; cmd.exe's `set VAR="C:\...\tok.json"` keeps the quotes as well.
            throw new ConfigurationException(
                overrideText is not null
                    ? variable + " is not a valid path; set it to the token file's path without quotes"
                    : "the token file's folder (" + (platform == Platform.Windows ? "APPDATA" : "XDG_CONFIG_HOME")
                        + " or the home folder) is not a valid path; fix it, or set " + variable
                        + " to the token file's full path");
        }
    }

    /// <summary>
    /// The per-user default token file of <paramref name="environment"/>, whatever the token-file variables say
    /// (<c>token.json</c> or <c>sandbox-token.json</c> in the per-user folder), or <see langword="null"/> when that folder
    /// cannot be resolved.
    /// </summary>
    /// <param name="env">The environment.</param>
    /// <param name="environment">Whose file.</param>
    /// <returns>The absolute path, or <see langword="null"/>.</returns>
    public static string? DefaultPath(IEnvironment env, TradeSmartEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(env);
        try
        {
            return ResolvePath(new WithoutOverride(env), environment);
        }
        catch (ConfigurationException)
        {
            return null;
        }
    }

    /// <summary>The default file name of <paramref name="environment"/>.</summary>
    private static string FileNameOf(TradeSmartEnvironment environment) =>
        environment == TradeSmartEnvironment.Sandbox ? SandboxFileName : FileName;

    /// <summary>The home folder; a <see cref="ConfigurationException"/> naming its variable when it is unknown.</summary>
    private static string Home(IEnvironment env, string tokenFileVariable)
    {
        string home = Whitespace.Strip(env.HomeFolder);
        if (home.Length == 0)
        {
            string variable = env.Platform == Platform.Windows ? "USERPROFILE" : "HOME";
            throw new ConfigurationException(
                "cannot find the home folder: " + variable + " is not set; set it, or set " + tokenFileVariable
                + " to the token file's path");
        }

        return LocalSeparators(home, env.Platform);
    }

    /// <summary>
    /// A Windows path with this host's separator, so the Windows rules also run (in tests) on a host whose separator
    /// is <c>/</c>. A no-op on Windows itself and for <see cref="Platform.Posix"/>.
    /// </summary>
    private static string LocalSeparators(string text, Platform platform) =>
        platform == Platform.Windows && Path.DirectorySeparatorChar != '\\'
            ? text.Replace('\\', Path.DirectorySeparatorChar)
            : text;

    // ---- read ------------------------------------------------------------------------------------------

    /// <summary>Reads the saved login at <paramref name="path"/> with this host's platform rules.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="timeProvider">This computer's clock.</param>
    /// <returns>The login, or <see langword="null"/> when there is no file.</returns>
    /// <exception cref="ConfigurationException">The file exists but cannot be used (see <see cref="Read(string, TimeProvider, Platform, TradeSmartEnvironment)"/>).</exception>
    public static StoredLogin? Read(string path, TimeProvider timeProvider) =>
        Read(path, timeProvider, ProcessEnvironment.CurrentPlatform);

    /// <summary>
    /// Reads the saved login at <paramref name="path"/>. Every field must be a non-blank string (trimmed); the
    /// timestamps must match the accepted form exactly; an <c>issued_at</c> more than 5 minutes after
    /// <paramref name="timeProvider"/>'s time refuses the file, and <c>expires_at</c> is capped at the first 06:00 IST
    /// after <c>issued_at</c>, so an edited file cannot extend the token's validity. A token that cannot be sent in a
    /// header (anything but visible ASCII, contract §6.3) refuses the file too.
    /// </summary>
    /// <remarks>
    /// On <see cref="Platform.Posix"/> the mode is read from the opened handle (<c>fstat</c>, so no other file can be
    /// swapped in between the check and the read) and any group or other bit refuses the file. .NET has no API for a
    /// file's owner; the owner rule of contract §6.5 follows from the mode rule for a process without root rights:
    /// such a process can open a file of another user only through a group or other bit, or through a POSIX ACL entry,
    /// which shows in the group bits (the ACL mask). Deviation from the reference SDK: a process running as root (or
    /// with the DAC-override capability) and a file readable through a macOS extended ACL are not caught, since such a
    /// file can be opened with mode <c>0600</c> while owned by another user.
    /// </remarks>
    /// <param name="path">The token file.</param>
    /// <param name="timeProvider">This computer's clock.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <param name="environment">
    /// The environment the caller is in: a file that holds the other one's login is refused (the file's <c>environment</c> field,
    /// absent for production).
    /// </param>
    /// <returns>The login, or <see langword="null"/> when there is no file.</returns>
    /// <exception cref="ConfigurationException">
    /// The file exists but cannot be used; the message names the file and the problem, never its contents.
    /// </exception>
    public static StoredLogin? Read(
        string path,
        TimeProvider timeProvider,
        Platform platform,
        TradeSmartEnvironment environment = TradeSmartEnvironment.Production)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(timeProvider);
        string? text = ReadPrivateText(path, platform, problem => Refuse(path, problem));
        if (text is null)
        {
            return null;
        }

        object? data;
        try
        {
            data = JsonReader.Parse(text);
        }
        catch (JsonParseException)
        {
            throw Refuse(path, "is not valid JSON");
        }

        if (data is not OrderedMap map)
        {
            throw Refuse(path, "is not a JSON object");
        }

        TradeSmartEnvironment fileEnvironment = EnvironmentOf(map, path);
        if (fileEnvironment != environment)
        {
            // It names the login command of the caller's environment: FromEnv adds no second login hint.
            throw new OtherEnvironmentLoginException(
                "the saved login at " + path + " is for " + Environments.Describe(fileEnvironment) + "; log in with: "
                    + Environments.LoginCommand(environment));
        }

        DateTimeOffset issuedAt = Timestamp(map, "issued_at", path);
        if (issuedAt > timeProvider.GetUtcNow() + IssueSkew)
        {
            // Otherwise the 06:00 IST cap below, anchored on issued_at, would not bound anything.
            throw Refuse(path, "has an 'issued_at' in the future (check this computer's clock); log in again");
        }

        DateTimeOffset stored = Timestamp(map, "expires_at", path);
        DateTimeOffset cap = Expiry.Next(issuedAt);
        DateTimeOffset expiresAt = stored < cap ? stored : cap;
        string token = Field(map, "access_token", path);
        if (!TokenText.IsSendable(token))
        {
            throw Refuse(
                path,
                "has an 'access_token' with characters that cannot be sent (only printable ASCII is allowed); log in"
                + " again");
        }

        string clientId = Field(map, "client_id", path);
        return new StoredLogin(clientId, new Secret(token), issuedAt, expiresAt);
    }

    private static ConfigurationException Refuse(string path, string problem) =>
        new("the saved login at " + path + " " + problem);

    /// <summary>
    /// The environment a parsed token file holds: no <c>environment</c> field is production; the value is stripped and
    /// ASCII case folded; any other value (also a non-string) refuses the file.
    /// </summary>
    private static TradeSmartEnvironment EnvironmentOf(OrderedMap map, string path) =>
        FieldEnvironment(map) ?? throw Refuse(path, "has an invalid 'environment'");

    private static TradeSmartEnvironment? FieldEnvironment(OrderedMap map)
    {
        if (!map.TryGetValue("environment", out object? value))
        {
            return TradeSmartEnvironment.Production;
        }

        if (value is not string text)
        {
            return null;
        }

        string stripped = Whitespace.Strip(text);
        return Environments.Parse(stripped.All(c => c < 0x80) ? stripped.ToLowerInvariant() : stripped);
    }

    /// <summary>
    /// The environment the file at <paramref name="path"/> holds, or <see langword="null"/> when that cannot be told
    /// (no file, not readable, not a JSON object, or a bad <c>environment</c> value): the save and logout refusals judge
    /// only a file whose environment is known.
    /// </summary>
    /// <param name="path">The token file.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <returns>The environment, or <see langword="null"/>.</returns>
    public static TradeSmartEnvironment? FileEnvironment(string path, Platform platform)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            // Judged whatever its permissions (a loose-mode file still names its environment): no mode check, but the
            // same by-path refusal of a FIFO or device and the same size limit as any private read.
            string? text = ReadPrivateText(path, platform, problem => Refuse(path, problem), checkMode: false);
            return text is not null && JsonReader.Parse(text) is OrderedMap map ? FieldEnvironment(map) : null;
        }
        catch (Exception e) when (e is ConfigurationException or JsonParseException)
        {
            return null;
        }
    }

    /// <summary>Why a login must not be saved over <paramref name="path"/> in <paramref name="environment"/>, or <see langword="null"/>.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="environment">The environment of the login about to be saved.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <param name="pathArg"><paramref name="path"/> as one command-line argument (the removal command the refusal names).</param>
    /// <param name="variableSet">Whether <c>TRADESMART_ENVIRONMENT</c> is set (not blank).</param>
    /// <returns>The refusal text, or <see langword="null"/> when saving is allowed.</returns>
    public static string? RefuseSave(
        string path, TradeSmartEnvironment environment, Platform platform, string pathArg, bool variableSet) =>
        FileEnvironment(path, platform) is { } held && held != environment
            ? Environments.SaveRefusal(path, held, pathArg, variableSet)
            : null;

    /// <summary>Why <paramref name="path"/> must not be removed by a logout in <paramref name="environment"/>, or <see langword="null"/>.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="environment">The environment of the logout.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <param name="pathArg">As for <see cref="RefuseSave"/>.</param>
    /// <param name="variableSet">As for <see cref="RefuseSave"/>.</param>
    /// <returns>The refusal text, or <see langword="null"/> when removing is allowed.</returns>
    public static string? RefuseLogout(
        string path, TradeSmartEnvironment environment, Platform platform, string pathArg, bool variableSet) =>
        FileEnvironment(path, platform) is { } held && held != environment
            ? Environments.LogoutRefusal(path, held, pathArg, variableSet)
            : null;

    /// <summary>The non-blank string <paramref name="key"/>, trimmed.</summary>
    private static string Field(OrderedMap map, string key, string path) =>
        map.TryGetValue(key, out object? value) && value is string text && !Whitespace.IsBlank(text)
            ? Whitespace.Strip(text)
            : throw Refuse(path, "has no usable '" + key + "'");

    private static DateTimeOffset Timestamp(OrderedMap map, string key, string path) =>
        ParseTimestamp(Field(map, key, path)) ?? throw Refuse(path, "has an invalid '" + key + "'");

    /// <summary>
    /// A token-file timestamp: exactly <c>YYYY-MM-DDTHH:MM:SS</c>, optionally <c>.</c> and 1 to 9 fraction digits (more
    /// than 6 are truncated), then <c>Z</c>, <c>z</c> or <c>±HH:MM</c>; <see langword="null"/> for any other form or a
    /// date and time that does not exist. An offset beyond <see cref="DateTimeOffset"/>'s ±14:00 (Python accepts any
    /// offset under 24 hours) keeps its instant at <c>+00:00</c>.
    /// </summary>
    /// <param name="text">The trimmed text.</param>
    /// <returns>The instant, or <see langword="null"/>.</returns>
    internal static DateTimeOffset? ParseTimestamp(string text)
    {
        Match m = TimestampPattern().Match(text);
        if (!m.Success)
        {
            return null;
        }

        DateTime local;
        try
        {
            local = new DateTime(
                Number(m, "year"), Number(m, "month"), Number(m, "day"),
                Number(m, "hour"), Number(m, "minute"), Number(m, "second"),
                DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        Group fraction = m.Groups["fraction"];
        if (fraction.Success)
        {
            string micros = fraction.Value.Length > 6 ? fraction.Value[..6] : fraction.Value.PadRight(6, '0');
            local = local.AddTicks(int.Parse(micros, NumberStyles.None, CultureInfo.InvariantCulture) * 10L);
        }

        int offsetMinutes = 0;
        if (m.Groups["sign"].Success)
        {
            offsetMinutes = (Number(m, "offsetHours") * 60) + Number(m, "offsetMinutes");
            if (offsetMinutes > MaxOffsetMinutes)
            {
                return null;
            }

            if (m.Groups["sign"].Value == "-")
            {
                offsetMinutes = -offsetMinutes;
            }
        }

        long utcTicks = local.Ticks - (offsetMinutes * TimeSpan.TicksPerMinute);
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
        {
            return null;
        }

        if (Math.Abs(offsetMinutes) > DotNetMaxOffsetMinutes)
        {
            return new DateTimeOffset(utcTicks, TimeSpan.Zero);
        }

        return new DateTimeOffset(local, TimeSpan.FromMinutes(offsetMinutes));
    }

    private static int Number(Match m, string group) =>
        int.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The only accepted timestamp form (ASCII digits only: <c>\d</c> would match other scripts' digits).</summary>
    [GeneratedRegex(
        @"\A(?<year>[0-9]{4})-(?<month>[0-9]{2})-(?<day>[0-9]{2})T(?<hour>[0-9]{2}):(?<minute>[0-9]{2}):(?<second>[0-9]{2})"
        + @"(?:\.(?<fraction>[0-9]{1,9}))?(?:[Zz]|(?<sign>[+-])(?<offsetHours>[0-9]{2}):(?<offsetMinutes>[0-9]{2}))\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex TimestampPattern();

    /// <summary>
    /// The UTF-8 text of a private file (the token file, the saved keys of contract §6.7), or <see langword="null"/>
    /// when there is none. On <see cref="Platform.Posix"/> (on a Unix host) the mode of the opened handle is checked
    /// before anything is read, so the check and the read see the same file. An entry that is empty or not a regular
    /// file (a FIFO, a device: they have no length) or longer than <see cref="MaxPrivateFileBytes"/> is refused by its
    /// path before it is opened, so a read never waits on a FIFO; the read itself stops past the limit too.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="platform">Whose permission rules apply.</param>
    /// <param name="refuse">
    /// Builds the exception for a problem (<c>"cannot be read"</c>, <c>"has unsafe permissions ..."</c>); the caller
    /// names the file in it, never its contents.
    /// </param>
    /// <param name="checkMode">
    /// Whether the Unix mode is checked: every read of a login or of saved keys; not the environment judge of the save
    /// and logout refusals (contract §6.8), which judges a loose-mode file too.
    /// </param>
    /// <returns>The text, or <see langword="null"/> when the file or its folder does not exist.</returns>
    internal static string? ReadPrivateText(
        string path, Platform platform, Func<string, Exception> refuse, bool checkMode = true)
    {
        // Checked by path before the file is opened: opening a FIFO waits for a writer, and a device never ends. A
        // FIFO, a device or a socket has no length, so an empty entry is refused unopened, as is one over the limit. A
        // symbolic link (such as /dev/stdin) is judged by the file it finally leads to, which is what the open reads.
        try
        {
            var entry = new FileInfo(path);
            if (entry.LinkTarget is not null && entry.ResolveLinkTarget(returnFinalTarget: true) is FileInfo { Exists: true } final)
            {
                entry = final;
            }

            if (entry.Exists)
            {
                long length = entry.Length;
                if (length == 0)
                {
                    throw refuse(EmptyOrNotRegular);
                }

                if (length > MaxPrivateFileBytes)
                {
                    throw refuse(PrivateFileTooLarge);
                }
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw refuse("cannot be read");
        }

        FileStream stream;
        try
        {
            // FileShare.Delete: on Windows a concurrent read must never block another process's File.Move over it.
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw refuse("cannot be read");
        }

        byte[] bytes;
        using (stream)
        {
            if (checkMode && platform == Platform.Posix && !OperatingSystem.IsWindows())
            {
                UnixFileMode mode;
                try
                {
                    mode = File.GetUnixFileMode(stream.SafeFileHandle);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw refuse("cannot be read");
                }

                if ((mode & GroupOrOthers) != 0)
                {
                    throw refuse(
                        "has unsafe permissions (group or others can access it); delete it and log in again, or"
                        + " restrict it with chmod 600");
                }
            }

            try
            {
                // Never more than the limit and one byte, even if the file grew after the check above.
                byte[] buffer = new byte[MaxPrivateFileBytes + 1];
                int length = 0;
                int read;
                while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
                {
                    length += read;
                }

                if (length > MaxPrivateFileBytes)
                {
                    throw refuse(PrivateFileTooLarge);
                }

                bytes = buffer[..length];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw refuse("cannot be read");
            }
        }

        try
        {
            return Checksum.StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw refuse("cannot be read");
        }
    }

    // ---- write -----------------------------------------------------------------------------------------

    /// <summary>
    /// The text of a timestamp as written: <c>YYYY-MM-DDTHH:MM:SS±HH:MM</c> at the value's own offset, seconds
    /// precision (the fraction is dropped), never <c>Z</c>.
    /// </summary>
    /// <param name="value">The instant and offset to write.</param>
    /// <returns>The text.</returns>
    public static string FormatTimestamp(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond)).ToString(WriteFormat, CultureInfo.InvariantCulture);

    /// <summary>Writes the login to <paramref name="path"/> atomically with this host's platform rules.</summary>
    /// <param name="path">The token file.</param>
    /// <param name="login">The login to save.</param>
    /// <exception cref="IOException">The folder or file cannot be written; no partial or temp file is left.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or file cannot be written.</exception>
    public static void Write(string path, StoredLogin login) => Write(path, login, ProcessEnvironment.CurrentPlatform);

    /// <summary>
    /// Writes the login to <paramref name="path"/> atomically (see <see cref="WritePrivate"/>).
    /// </summary>
    /// <param name="path">The token file.</param>
    /// <param name="login">The login to save.</param>
    /// <param name="platform">Whose permission rules apply (Unix modes are set only on a Unix host).</param>
    /// <param name="afterTempWritten">A test seam called with the temp file's path before the move.</param>
    /// <param name="folderCheck">What to do about an existing folder open to group or others; <see langword="null"/>: nothing.</param>
    /// <param name="environment">The environment of the login: the sandbox's file carries <c>"environment": "sandbox"</c> as its last field.</param>
    /// <exception cref="IOException">The folder or file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or file cannot be written.</exception>
    public static void Write(
        string path,
        StoredLogin login,
        Platform platform,
        Action<string>? afterTempWritten = null,
        FolderCheck? folderCheck = null,
        TradeSmartEnvironment environment = TradeSmartEnvironment.Production)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(login);
        WritePrivate(path, Encoding.ASCII.GetBytes(Serialize(login, environment)), platform, afterTempWritten, folderCheck: folderCheck);
    }

    /// <summary>
    /// Writes a private file (the token file, the saved keys of contract §6.7) atomically: a missing folder is created
    /// (<c>0700</c> on Unix), a temp file <c>.&lt;name&gt;.&lt;16 hex&gt;.tmp</c> is created exclusively in that folder
    /// (<c>0600</c> on Unix; on Windows with an owner-only access list and nothing inherited, see
    /// <see cref="OwnerOnlyFile"/>), written, flushed to disk (<c>Flush(true)</c>) and moved over <paramref name="path"/>
    /// (<c>File.Move(..., overwrite: true)</c>, an atomic rename on Unix and a replacing move on Windows, which keeps
    /// the access list). On failure the temp file is deleted and an existing file is left as it was.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="payload">The bytes to write.</param>
    /// <param name="platform">Whose permission rules apply (Unix modes are set only on a Unix host).</param>
    /// <param name="afterTempWritten">A test seam called with the temp file's path before the move.</param>
    /// <param name="createOwnerOnly">A test seam: creates the temp file under Windows rules.</param>
    /// <param name="folderCheck">
    /// What to do about an existing folder open to group or others on a Unix host (<see cref="CheckFolder"/>);
    /// <see langword="null"/> leaves it unchecked.
    /// </param>
    /// <exception cref="IOException">The folder or file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder or file cannot be written.</exception>
    internal static void WritePrivate(
        string path,
        byte[] payload,
        Platform platform,
        Action<string>? afterTempWritten = null,
        Func<string, FileStream>? createOwnerOnly = null,
        FolderCheck? folderCheck = null)
    {
        string target = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(target) ?? throw new IOException("the file has no folder");
        bool unixModes = platform == Platform.Posix;

        if (!Directory.Exists(folder))
        {
            if (unixModes && !OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder, DirMode700);
                File.SetUnixFileMode(folder, DirMode700); // whatever the umask
            }
            else
            {
                Directory.CreateDirectory(folder);
            }
        }
        else if (unixModes && folderCheck is not null && !OperatingSystem.IsWindows())
        {
            CheckFolder(folder, folderCheck);
        }

        string temp = Path.Join(
            folder, "." + Path.GetFileName(target) + "." + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) + ".tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (unixModes && !OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = FileMode600;
        }

        // Created exclusively: if this throws, there is nothing of ours to clean up. Under Windows rules the file is
        // created with its owner-only access list (OwnerOnlyFile), before anything is written.
        FileStream stream = platform == Platform.Windows
            ? (createOwnerOnly ?? OwnerOnlyFile.CreateNew)(temp)
            : new FileStream(temp, options);
        try
        {
            using (stream)
            {
                if (unixModes && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(stream.SafeFileHandle, FileMode600); // whatever the umask
                }

                stream.Write(payload);
                stream.Flush(flushToDisk: true);
            }

            afterTempWritten?.Invoke(temp);
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// An existing folder open to group or others (Unix): the SDK's own folder (<see cref="FolderCheck.SdkFolder"/>, not a
    /// link) loses its group and other bits (the owner's, setgid and sticky stay), with one note; a folder this user
    /// does not own refuses the change, which is a warning. Any other folder, or the SDK's folder when it is a link (a
    /// change would reach the folder it points to), is never changed: a warning when group or others can write to it,
    /// so they could replace the saved files (only reading or listing it reveals no secret, the files being
    /// <c>0600</c>). A mode that cannot be read or changed is a warning and the save goes on. Notes name the folder's
    /// last segment only.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void CheckFolder(string folder, FolderCheck check)
    {
        string name = Path.GetFileName(folder);
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(folder);
            if ((mode & GroupOrOthers) == 0)
            {
                return;
            }

            bool own = check.SdkFolder is { } sdk
                && string.Equals(Path.TrimEndingDirectorySeparator(sdk), folder, StringComparison.Ordinal)
                && new DirectoryInfo(folder).LinkTarget is null;
            if (!own)
            {
                if ((mode & GroupOrOthersWrite) != 0)
                {
                    check.Notice(
                        "Warning: group or others can write to the folder '" + name + "': other users of this computer"
                        + " could replace the saved files; restrict it with chmod 700.");
                }

                return;
            }

            File.SetUnixFileMode(folder, mode & ~GroupOrOthers);
            check.Notice("Restricted the folder '" + name + "' to its owner (group or others could access it).");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            check.Notice(
                "Warning: could not restrict the folder '" + name + "' to its owner (" + e.GetType().Name
                + "): other users of this computer may be able to replace the saved files.");
        }
    }

    /// <summary>
    /// The check of a save made for <paramref name="env"/>: its SDK folder is the folder of the default token file
    /// (<c>TRADESMART_TOKEN_FILE</c> ignored), or <see langword="null"/> when that cannot be resolved.
    /// </summary>
    /// <param name="env">The environment.</param>
    /// <param name="notice">Receives each note.</param>
    /// <returns>The check.</returns>
    public static FolderCheck FolderCheckFor(IEnvironment env, Action<string> notice)
    {
        ArgumentNullException.ThrowIfNull(env);
        string? folder;
        try
        {
            folder = Path.GetDirectoryName(ResolvePath(new WithoutOverride(env)));
        }
        catch (ConfigurationException)
        {
            folder = null;
        }

        return new FolderCheck(folder, notice);
    }

    private static void TryDelete(string temp)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The original failure is the one to report.
        }
    }

    /// <summary>The file's JSON, ASCII only (other characters escaped as <c>\uXXXX</c>, as Python's <c>json.dumps</c>).</summary>
    private static string Serialize(StoredLogin login, TradeSmartEnvironment environment)
    {
        var json = new StringBuilder("{");
        Member(json, "client_id", login.ClientId).Append(", ");
        Member(json, "access_token", login.AccessToken.Reveal()).Append(", ");
        Member(json, "issued_at", FormatTimestamp(login.IssuedAt)).Append(", ");
        Member(json, "expires_at", FormatTimestamp(login.ExpiresAt));
        if (environment == TradeSmartEnvironment.Sandbox)
        {
            Member(json.Append(", "), "environment", "sandbox");
        }

        return json.Append('}').ToString();
    }

    private static StringBuilder Member(StringBuilder json, string key, string value) =>
        Quoted(Quoted(json, key).Append(": "), value);

    private static StringBuilder Quoted(StringBuilder json, string text)
    {
        json.Append('"');
        foreach (char c in text)
        {
            switch (c)
            {
                case '"':
                    json.Append("\\\"");
                    break;
                case '\\':
                    json.Append(@"\\");
                    break;
                case '\n':
                    json.Append(@"\n");
                    break;
                case '\r':
                    json.Append(@"\r");
                    break;
                case '\t':
                    json.Append(@"\t");
                    break;
                default:
                    if (c is < ' ' or > '~')
                    {
                        json.Append(@"\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        json.Append(c);
                    }

                    break;
            }
        }

        return json.Append('"');
    }

    /// <summary>
    /// The environment without <c>TRADESMART_TOKEN_FILE</c> and <c>TRADESMART_SANDBOX_TOKEN_FILE</c>: where the default
    /// token files live.
    /// </summary>
    private sealed class WithoutOverride(IEnvironment inner) : IEnvironment
    {
        public string HomeFolder => inner.HomeFolder;

        public Platform Platform => inner.Platform;

        public string CurrentDirectory => inner.CurrentDirectory;

        public string? Get(string name)
        {
            StringComparison comparison =
                inner.Platform == Platform.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(name, EnvVar, comparison)
                || string.Equals(name, Environments.VariablesFor(TradeSmartEnvironment.Sandbox).TokenFile, comparison)
                ? null
                : inner.Get(name);
        }
    }
}
