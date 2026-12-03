using System.Runtime.Versioning;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>The token file's location rules, reader checks and atomic writer (contract §6.5).</summary>
public sealed class TokenFileTests : IDisposable
{
    private const string IssuedAt = "2026-11-10T09:15:30+05:30";
    private const string ExpiresAt = "2026-11-11T06:00:00+05:30";
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly List<TestEnvironment> _environments = [];

    public void Dispose()
    {
        foreach (TestEnvironment environment in _environments)
        {
            environment.Dispose();
        }
    }

    private TestEnvironment Env(Platform platform, params (string Name, string? Value)[] variables)
    {
        var environment = TestEnvironment.Create(variables.ToDictionary(v => v.Name, v => v.Value), platform);
        _environments.Add(environment);
        return environment;
    }

    private static StoredLogin Login(string token = TokenFiles.Token, string clientId = TokenFiles.ClientId)
    {
        var issued = new DateTimeOffset(2026, 11, 10, 9, 15, 30, new TimeSpan(5, 30, 0));
        return new StoredLogin(clientId, new Secret(token), issued, AccessToken.Of(token, issued).ExpiresAt);
    }

    // ---- location ---------------------------------------------------------------------------------

    [Fact]
    public void WindowsWithoutAppDataUsesTheRoamingFolderUnderHome()
    {
        TestEnvironment env = Env(Platform.Windows, ("TRADESMART_TOKEN_FILE", null), ("APPDATA", null));

        string expected = Path.Join(env.Get("USERPROFILE"), "AppData", "Roaming", "tradesmart", "token.json");
        Assert.Equal(Path.GetFullPath(expected), TokenFile.ResolvePath(env));
    }

    [Fact]
    public void WindowsUsesAppData()
    {
        TestEnvironment env = Env(Platform.Windows, ("TRADESMART_TOKEN_FILE", null));

        Assert.Equal(Path.Join(env.Get("APPDATA"), "tradesmart", "token.json"), TokenFile.ResolvePath(env));
    }

    [Fact]
    public void WindowsLooksNamesUpIgnoringCase()
    {
        // Windows' own environment ignores the letter case of names; the injected one does the same.
        TestEnvironment env = Env(Platform.Windows, ("TRADESMART_TOKEN_FILE", null), ("APPDATA", null));
        string folder = Path.Join(env.Root, "mixed-case");
        TestEnvironment mixed = Env(
            Platform.Windows, ("TRADESMART_TOKEN_FILE", null), ("APPDATA", null), ("AppData", folder));

        Assert.Equal(env.Get("USERPROFILE"), env.Get("userprofile"));
        Assert.Equal(Path.Join(folder, "tradesmart", "token.json"), TokenFile.ResolvePath(mixed));
    }

    [Fact]
    public void PosixLooksNamesUpWithTheirCase()
    {
        string folder = "/elsewhere";
        TestEnvironment env = Env(
            Platform.Posix, ("TRADESMART_TOKEN_FILE", null), ("XDG_CONFIG_HOME", null), ("xdg_config_home", folder));

        Assert.Equal(
            Path.GetFullPath(Path.Join(env.Get("HOME"), ".config", "tradesmart", "token.json")),
            TokenFile.ResolvePath(env));
    }

    [Fact]
    public void WindowsHomeComesFromUserProfileElseHomeDriveAndHomePath()
    {
        string drive = Path.Join(Path.GetTempPath(), "drive");
        TestEnvironment env = Env(
            Platform.Windows,
            ("TRADESMART_TOKEN_FILE", null),
            ("APPDATA", null),
            ("USERPROFILE", null),
            ("HOMEDRIVE", drive),
            ("HOMEPATH", "\\Users\\synth"));

        Assert.Equal(
            Path.GetFullPath(Path.Join(drive, "Users", "synth", "AppData", "Roaming", "tradesmart", "token.json")),
            TokenFile.ResolvePath(env));
    }

    [Fact]
    public void PosixUsesXdgConfigHomeElseDotConfig()
    {
        TestEnvironment xdg = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", null));
        TestEnvironment home = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", null), ("XDG_CONFIG_HOME", " "));

        Assert.Equal(Path.Join(xdg.Get("XDG_CONFIG_HOME"), "tradesmart", "token.json"), TokenFile.ResolvePath(xdg));
        Assert.Equal(
            Path.GetFullPath(Path.Join(home.Get("HOME"), ".config", "tradesmart", "token.json")),
            TokenFile.ResolvePath(home));
    }

    [Fact]
    public void WindowsTildeBackslashIsTheHomeFolder()
    {
        TestEnvironment env = Env(Platform.Windows, ("TRADESMART_TOKEN_FILE", "~\\tok.json"));

        Assert.Equal(Path.GetFullPath(Path.Join(env.Get("USERPROFILE"), "tok.json")), TokenFile.ResolvePath(env));
    }

    [Fact]
    public void TildeSlashIsTheHomeFolderOnEitherPlatform()
    {
        TestEnvironment windows = Env(Platform.Windows, ("TRADESMART_TOKEN_FILE", "~/tok.json"));
        TestEnvironment posix = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", "~/tok.json"));
        TestEnvironment alone = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", "~"));

        Assert.Equal(Path.GetFullPath(Path.Join(windows.Get("USERPROFILE"), "tok.json")), TokenFile.ResolvePath(windows));
        Assert.Equal(Path.GetFullPath(Path.Join(posix.Get("HOME"), "tok.json")), TokenFile.ResolvePath(posix));
        Assert.Equal(Path.GetFullPath(alone.Get("HOME")!), TokenFile.ResolvePath(alone));
    }

    [Fact]
    public void PosixTildeBackslashIsAnOrdinaryFileName()
    {
        // As Python's expanduser: on POSIX a backslash is part of a file name, so "~\tok.json" is a relative name.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash is a separator on a Windows host");
        TestEnvironment env = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", "~\\tok.json"));

        Assert.Equal(Path.Join(env.CurrentDirectory, "~\\tok.json"), TokenFile.ResolvePath(env));
    }

    [Fact]
    public void RelativePathIsMadeAbsoluteAgainstTheCurrentFolder()
    {
        TestEnvironment env = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", "sub/../logins/tok.json"));

        Assert.Equal(Path.Join(env.CurrentDirectory, "logins", "tok.json"), TokenFile.ResolvePath(env));
    }

    [Fact]
    public void OverrideIsStrippedAndBlankCountsAsUnset()
    {
        string file = Path.Join(Path.GetTempPath(), "padded", "tok.json");
        TestEnvironment padded = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", " " + file + "\n"));
        TestEnvironment blank = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", " \t"));

        Assert.Equal(file, TokenFile.ResolvePath(padded));
        Assert.Equal(Path.Join(blank.Get("XDG_CONFIG_HOME"), "tradesmart", "token.json"), TokenFile.ResolvePath(blank));
    }

    [Theory]
    [InlineData(false, "HOME")]
    [InlineData(true, "USERPROFILE")]
    public void UnknownHomeFolderIsAConfigurationErrorNamingItsVariable(bool windows, string variable)
    {
        TestEnvironment env = Env(
            windows ? Platform.Windows : Platform.Posix,
            ("TRADESMART_TOKEN_FILE", null),
            ("APPDATA", null),
            ("XDG_CONFIG_HOME", null),
            ("HOME", null),
            ("USERPROFILE", null));

        ConfigurationException thrown = Assert.Throws<ConfigurationException>(() => TokenFile.ResolvePath(env));
        Assert.Contains(variable, thrown.Message, StringComparison.Ordinal);
        Assert.Contains("TRADESMART_TOKEN_FILE", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenFilePathTheFileSystemRefusesIsAConfigurationErrorWithoutTheValue()
    {
        TestEnvironment env = Env(Platform.Posix, ("TRADESMART_TOKEN_FILE", "bad\0name"));

        ConfigurationException thrown = Assert.Throws<ConfigurationException>(() => TokenFile.ResolvePath(env));
        Assert.Contains("TRADESMART_TOKEN_FILE", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad", thrown.Message, StringComparison.Ordinal);
    }

    // ---- read --------------------------------------------------------------------------------------

    [Fact]
    public void MissingFileIsNoLogin()
    {
        TestEnvironment env = Env(Platform.Posix);

        Assert.Null(TokenFile.Read(env.Get("TRADESMART_TOKEN_FILE")!, new FakeClock(Now)));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void FileOpenToOthersIsRefusedOnPosix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, IssuedAt, ExpiresAt);
        File.SetUnixFileMode(
            path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now), Platform.Posix));

        Assert.Contains(path, thrown.Message, StringComparison.Ordinal);
        Assert.Contains("unsafe permissions", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("chmod 600", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TokenFiles.Token, thrown.Message, StringComparison.Ordinal);

        // Windows does not enforce mode bits (the per-user profile folder protects the file).
        Assert.NotNull(TokenFile.Read(path, new FakeClock(Now), Platform.Windows));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void GroupWriteAloneIsRefusedOnPosix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, IssuedAt, ExpiresAt);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);

        Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now), Platform.Posix));
    }

    [Fact]
    public void TokenWithTrailingLineBreakIsReadWithoutIt()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, IssuedAt, ExpiresAt, clientId: " SYNTH01\t", token: TokenFiles.Token + "\r\n");

        StoredLogin? login = TokenFile.Read(path, new FakeClock(Now));

        Assert.NotNull(login);
        Assert.Equal(TokenFiles.Token, login.AccessToken.Reveal());
        Assert.Equal(TokenFiles.ClientId, login.ClientId);
    }

    [Theory]
    [InlineData("synthetic-töken")]
    [InlineData("synthetic token")]
    [InlineData("synthetic\ttoken")]
    public void TokenThatCannotBeSentIsRefusedWithoutShowingIt(string token)
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, IssuedAt, ExpiresAt, token: token);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now)));

        Assert.Contains(path, thrown.Message, StringComparison.Ordinal);
        Assert.Contains("access_token", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{not json", "is not valid JSON")]
    [InlineData("[]", "is not a JSON object")]
    [InlineData("{\"client_id\":\"SYNTH01\",\"access_token\":\"synthetic-token-0001\",\"issued_at\":\"2026-11-10T09:15:30+05:30\"}", "'expires_at'")]
    [InlineData("{\"client_id\":\" \",\"access_token\":\"synthetic-token-0001\",\"issued_at\":\"2026-11-10T09:15:30+05:30\",\"expires_at\":\"2026-11-11T06:00:00+05:30\"}", "'client_id'")]
    [InlineData("{\"client_id\":\"SYNTH01\",\"access_token\":7,\"issued_at\":\"2026-11-10T09:15:30+05:30\",\"expires_at\":\"2026-11-11T06:00:00+05:30\"}", "'access_token'")]
    [InlineData("{\"client_id\":\"SYNTH01\",\"access_token\":\"synthetic-token-0001\",\"issued_at\":\"2026-13-10T09:15:30+05:30\",\"expires_at\":\"2026-11-11T06:00:00+05:30\"}", "invalid 'issued_at'")]
    [InlineData("{\"client_id\":\"SYNTH01\",\"access_token\":\"synthetic-token-0001\",\"issued_at\":\"2026-11-10T09:15:30+05:30\",\"expires_at\":\"2026-11-11T06:00:00+24:00\"}", "invalid 'expires_at'")]
    public void UnusableFileIsRefusedNamingTheProblemNotTheContents(string text, string problem)
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteText(path, text);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now)));

        Assert.Contains(path, thrown.Message, StringComparison.Ordinal);
        Assert.Contains(problem, thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TokenFiles.Token, thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-11-10T14:00:00+15:00", "2026-11-09T23:00:00+00:00")]
    [InlineData("2026-11-09T00:00:00-23:59", "2026-11-09T23:59:00+00:00")]
    [InlineData("2026-11-10T06:00:00+05:60", "2026-11-10T00:00:00+00:00")]
    public void OffsetsPythonAcceptsBeyondDotNetsRangeAreRead(string expiresAt, string instant)
    {
        // Python's reader takes any offset under 24 hours (and +05:60 as +06:00); a DateTimeOffset holds at most
        // +-14:00, so such an instant is kept at +00:00. Each expiry here is before the 06:00 IST cap (00:30Z).
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, "2026-11-10T00:00:00+00:00", expiresAt);

        StoredLogin? login = TokenFile.Read(path, new FakeClock(Now));

        Assert.NotNull(login);
        Assert.Equal(DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture), login.ExpiresAt);
    }

    [Fact]
    public void InvalidUtf8CannotBeRead()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteText(path, "{}");
        File.WriteAllBytes(path, [0x7B, 0xFF, 0x7D]);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now), Platform.Windows));

        Assert.Contains("cannot be read", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FolderInPlaceOfTheFileCannotBeRead()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        Directory.CreateDirectory(path);

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now)));

        Assert.Contains("cannot be read", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IssuedAtUpToFiveMinutesAheadIsAccepted()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFiles.WriteLogin(path, "2026-11-10T12:05:00+00:00", "2026-11-11T06:00:00+05:30");

        Assert.NotNull(TokenFile.Read(path, new FakeClock(Now)));
        Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now.AddTicks(-1))));
    }

    // ---- write -------------------------------------------------------------------------------------

    [Fact]
    public void WriteThenReadRoundTrips()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;

        TokenFile.Write(path, Login());
        StoredLogin? login = TokenFile.Read(path, new FakeClock(Now));

        Assert.NotNull(login);
        Assert.Equal(Login().IssuedAt, login.IssuedAt);
        Assert.Equal(Login().ExpiresAt, login.ExpiresAt);
        Assert.Equal(TokenFiles.ClientId, login.ClientId);
        Assert.Equal(TokenFiles.Token, login.AccessToken.Reveal());
        var written = (OrderedMap)JsonReader.Parse(File.ReadAllBytes(path))!;
        Assert.Equal(["client_id", "access_token", "issued_at", "expires_at"], written.Keys);
    }

    [Fact]
    public void WriteEscapesTextAsJson()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;

        TokenFile.Write(path, Login(clientId: "a\"b\\cé\n"));

        var written = (OrderedMap)JsonReader.Parse(File.ReadAllBytes(path))!;
        Assert.Equal("a\"b\\cé\n", written["client_id"]);
        Assert.All(File.ReadAllBytes(path), b => Assert.True(b < 0x80));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void WriteOnPosixMakesTheFileAndNewFolderOwnerOnly()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        TestEnvironment env = Env(Platform.Posix);
        string path = Path.Join(env.Root, "new", "deeper", "token.json");

        TokenFile.Write(path, Login(), Platform.Posix);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void WriteWithWindowsRulesCreatesTheTempFileThroughTheOwnerOnlyStepBeforeWritingIt()
    {
        // On Windows the temp file (moved over the target) is created with the owner-only access list,
        // so the secret is never in a file with the folder's inherited access. Unix rules never take that step.
        TestEnvironment env = Env(Platform.Windows);
        string path = Path.Join(env.Root, "acl", "token.json");
        var created = new List<string>();
        byte[] payload = "{\"secret\": \"synthetic\"}"u8.ToArray();

        TokenFile.WritePrivate(path, payload, Platform.Windows, createOwnerOnly: temp =>
        {
            created.Add(temp);
            Assert.False(File.Exists(temp)); // created by this step, exclusively
            return new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        });

        string temp = Assert.Single(created);
        Assert.Equal(Path.GetDirectoryName(path), Path.GetDirectoryName(temp));
        Assert.Matches(@"\A\.token\.json\.[0-9a-f]{16}\.tmp\z", Path.GetFileName(temp));
        Assert.Equal(payload, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!));

        if (!OperatingSystem.IsWindows())
        {
            TokenFile.WritePrivate(path, payload, Platform.Posix, createOwnerOnly: _ => throw new InvalidOperationException("never on Unix"));
            Assert.Equal(payload, File.ReadAllBytes(path));
        }
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void WriteOnWindowsGivesTheFileAnOwnerOnlyAccessListWithNothingInherited()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "access lists exist only on a Windows host");
        TestEnvironment env = Env(Platform.Windows);
        string path = Path.Join(env.Root, "new", "token.json");

        TokenFile.Write(path, Login(), Platform.Windows);

        OwnerOnlyAcls.AssertOwnerOnly(path);
        Assert.NotNull(TokenFile.Read(path, new FakeClock(Now), Platform.Windows));
    }

    [Fact]
    public void FailureAfterTheTempWriteLeavesNoPartialOrTempFile()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        string folder = Path.GetDirectoryName(path)!;
        string? temp = null;

        IOException thrown = Assert.Throws<IOException>(() => TokenFile.Write(path, Login(), ProcessEnvironment.CurrentPlatform, written =>
        {
            temp = written;
            Assert.True(File.Exists(written));
            throw new IOException("injected failure");
        }));

        Assert.Equal("injected failure", thrown.Message);
        Assert.NotNull(temp);
        Assert.Equal(folder, Path.GetDirectoryName(temp));
        Assert.Matches(@"\A\.token\.json\.[0-9a-f]{16}\.tmp\z", Path.GetFileName(temp));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Fact]
    public void FailureAfterTheTempWriteKeepsTheExistingFile()
    {
        TestEnvironment env = Env(Platform.Posix);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;
        TokenFile.Write(path, Login());
        byte[] before = File.ReadAllBytes(path);

        Assert.Throws<IOException>(() => TokenFile.Write(
            path, Login(token: "synthetic-token-0002"), ProcessEnvironment.CurrentPlatform, _ => throw new IOException("injected")));

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteReplacesAnExistingFile(bool windows)
    {
        Platform platform = windows ? Platform.Windows : Platform.Posix;
        Assert.SkipWhen(
            platform == Platform.Posix && OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        TestEnvironment env = Env(platform);
        string path = env.Get("TRADESMART_TOKEN_FILE")!;

        TokenFile.Write(path, Login(), platform);
        TokenFile.Write(path, Login(token: "synthetic-token-0002"), platform);

        StoredLogin? login = TokenFile.Read(path, new FakeClock(Now), platform);
        Assert.NotNull(login);
        Assert.Equal("synthetic-token-0002", login.AccessToken.Reveal());
        Assert.Equal([path], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void StoredLoginToStringMasksTheToken()
    {
        StoredLogin login = Login();

        Assert.DoesNotContain(TokenFiles.Token, login.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(TokenFiles.Token, login.ToAccessToken().ToString(), StringComparison.Ordinal);
        Assert.Equal(TokenFiles.Token, login.ToAccessToken().Value.Reveal());
        Assert.Equal(login.ExpiresAt, login.ToAccessToken().ExpiresAt);
    }
}
