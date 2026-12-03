using System.Runtime.Versioning;
using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The saved-keys file <c>credentials.json</c> of the login command (contract §6.7), shared byte for byte with the
/// Python, JavaScript and Java SDKs: format, merge rules, refusals, the private read and the atomic private write, and a
/// file written by Python (CRLF line endings, a differently cased client id, an entry with one key) read and rewritten
/// here with every other entry intact. All values are synthetic.
/// </summary>
public sealed class KeyFileTests : IDisposable
{
    private const string App = "synthetic-app-key";
    private const string SecretKey = "synthetic-secret-key";

    private const UnixFileMode Mode600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode Mode700 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly TestEnvironment _env = TestEnvironment.Create();

    public KeyFileTests() => Dir = Directory.CreateDirectory(Path.Join(_env.Root, "keys")).FullName;

    public void Dispose() => _env.Dispose();

    /// <summary>An empty folder of this test's own.</summary>
    private string Dir { get; }

    private string FilePath => Path.Join(Dir, KeyFile.FileName);

    /// <summary>Writes <paramref name="text"/> as the key file (UTF-8, no BOM), owner-only on a Unix host.</summary>
    private string Put(string text)
    {
        TokenFiles.WriteText(FilePath, text);
        return FilePath;
    }

    private static OrderedMap Json(string path) => (OrderedMap)JsonReader.Parse(File.ReadAllBytes(path))!;

    private static OrderedMap Clients(string path) => (OrderedMap)Json(path)["clients"]!;

    /// <summary>The clients as <c>id: field=value,field=value</c> lines in file order (field order kept).</summary>
    private static string[] Entries(string path) =>
        [.. Clients(path).Select(client => client.Key + ": " + string.Join(
            ",", ((OrderedMap)client.Value!).Select(field => field.Key + "=" + (string)field.Value!)))];

    private static string[] TempFiles(string folder) =>
        [.. Directory.EnumerateFileSystemEntries(folder).Where(name => name.EndsWith(".tmp", StringComparison.Ordinal))];

    private static string Doc(string clients) => "{\"version\": 1, \"clients\": " + clients + "}";

    // ---- location ------------------------------------------------------------------------------------

    [Fact]
    public void TheFileIsCredentialsJsonBesideTheTokenFile()
    {
        Assert.Equal("credentials.json", KeyFile.FileName);
        string token = Path.Join(Dir, "custom", "tok.json");

        Assert.Equal(Path.Join(Dir, "custom", "credentials.json"), KeyFile.PathFor(token));
    }

    [Fact]
    public void TheWindowsLocationIsBesideTheTokenFileInAppData()
    {
        using var env = TestEnvironment.Create(
            new Dictionary<string, string?> { ["TRADESMART_TOKEN_FILE"] = null }, Platform.Windows);

        Assert.Equal(
            Path.Join(env.Get("APPDATA"), "tradesmart", "credentials.json"),
            KeyFile.PathFor(TokenFile.ResolvePath(env)));
    }

    // ---- save and read ---------------------------------------------------------------------------------

    [Fact]
    public void SaveWritesTheSharedShapeAndReturnsThePath()
    {
        Assert.Equal(FilePath, KeyFile.Save(FilePath, "SYNTH01", App, SecretKey));

        Assert.StartsWith("{\n  \"version\": 1,\n  \"clients\": {\n", File.ReadAllText(FilePath), StringComparison.Ordinal);
        Assert.Equal(["version", "clients"], Json(FilePath).Keys);
        Assert.Equal(["SYNTH01: app_key=" + App + ",secret_key=" + SecretKey], Entries(FilePath));
        SavedKeys? keys = KeyFile.Read(FilePath, "SYNTH01");
        Assert.NotNull(keys);
        Assert.Equal(App, keys.AppKey);
        Assert.Equal(new Secret(SecretKey), keys.SecretKey);
    }

    [Fact]
    public void NoFileOrNoEntryIsNull()
    {
        Assert.Null(KeyFile.Read(FilePath, "SYNTH01"));
        Assert.Empty(KeyFile.ClientIds(FilePath));
        Assert.Null(KeyFile.Read(Path.Join(Dir, "missing-folder", KeyFile.FileName), "SYNTH01"));

        KeyFile.Save(FilePath, "SYNTH01", App, null);

        Assert.Null(KeyFile.Read(FilePath, "OTHER"));
    }

    [Fact]
    public void ClientIdsMatchIgnoringCaseAndAMissingKeyIsNull()
    {
        KeyFile.Save(FilePath, "Synth01", App, null);
        KeyFile.Save(FilePath, "OTHER", null, SecretKey);

        SavedKeys? keys = KeyFile.Read(FilePath, " SYNTH01 ");
        SavedKeys? other = KeyFile.Read(FilePath, "other");

        Assert.NotNull(keys);
        Assert.Equal(App, keys.AppKey);
        Assert.Null(keys.SecretKey);
        Assert.NotNull(other);
        Assert.Null(other.AppKey);
        Assert.Equal(new Secret(SecretKey), other.SecretKey);
    }

    [Fact]
    public void SaveMergesKeepingOtherEntriesAndReplacingADifferentlyCasedEntry()
    {
        KeyFile.Save(FilePath, "OTHER", "o", "p");
        KeyFile.Save(FilePath, "synth01", App, null);
        KeyFile.Save(FilePath, "SYNTH01", null, SecretKey);

        Assert.Equal(
            ["OTHER: app_key=o,secret_key=p", "SYNTH01: app_key=" + App + ",secret_key=" + SecretKey],
            Entries(FilePath));
    }

    [Fact]
    public void KeysAreTrimmedAndNothingToSaveIsRefusedLeavingTheFileAlone()
    {
        KeyFile.Save(FilePath, " SYNTH01 ", "  " + App + "\t", " \n");
        Assert.Equal(["SYNTH01: app_key=" + App], Entries(FilePath));
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.IsType<ArgumentException>(Record.Exception(() => KeyFile.Save(FilePath, "SYNTH01", null, null)));
        Assert.IsType<ArgumentException>(Record.Exception(() => KeyFile.Save(FilePath, "SYNTH01", " ", "\t")));
        ArgumentException blankId =
            Assert.IsType<ArgumentException>(Record.Exception(() => KeyFile.Save(FilePath, "  ", App, SecretKey)));

        Assert.Equal("clientId", blankId.ParamName);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    // An attribute stores its strings as UTF-8, which turns a lone surrogate into U+FFFD: the data names each
    // surrogate as <hi> (U+D800) or <lo> (U+DC00) and the test puts it in.
    [Theory]
    [InlineData("clientId", "SYN<hi>TH01", App, SecretKey)]
    [InlineData("appKey", "SYNTH01", "app<lo>key", SecretKey)]
    [InlineData("secretKey", "SYNTH01", App, "secret<hi>")]
    [InlineData("secretKey", "SYNTH01", null, "<lo><hi>")]
    public void AnUnpairedSurrogateIsRefusedNamingTheParameterAndNothingIsWritten(
        string parameter, string clientIdText, string? appKeyText, string secretKeyText)
    {
        static string? Lone(string? text) => text?.Replace("<hi>", "\uD800", StringComparison.Ordinal)
            .Replace("<lo>", "\uDC00", StringComparison.Ordinal);
        string clientId = Lone(clientIdText)!;
        string? appKey = Lone(appKeyText);
        string secretKey = Lone(secretKeyText)!;
        KeyFile.Save(FilePath, "OTHER", "o", "p");
        byte[] before = File.ReadAllBytes(FilePath);

        ArgumentException thrown = Assert.IsType<ArgumentException>(
            Record.Exception(() => KeyFile.Save(FilePath, clientId, appKey, secretKey)));

        Assert.Equal(parameter, thrown.ParamName);
        Assert.DoesNotContain("\uD800", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\uDC00", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(App, thrown.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Empty(TempFiles(Dir));
        Assert.Equal(["OTHER"], KeyFile.ClientIds(FilePath));
    }

    [Fact]
    public void APairedSurrogateIsSavedAndReadBack()
    {
        KeyFile.Save(FilePath, "SYNTH01", "app😀", SecretKey);

        Assert.Equal("app😀", KeyFile.Read(FilePath, "SYNTH01")?.AppKey);
    }

    [Fact]
    public void NothingToSaveWritesNoFile()
    {
        ArgumentException thrown =
            Assert.IsType<ArgumentException>(Record.Exception(() => KeyFile.Save(FilePath, "SYNTH01", null, null)));

        Assert.Contains("nothing to save", thrown.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void AsciiClientIdsAreSortedByCodePoint()
    {
        KeyFile.Save(FilePath, "b", App, null);
        KeyFile.Save(FilePath, "A", App, null);
        KeyFile.Save(FilePath, "C", App, null);

        Assert.Equal(["A", "C", "b"], KeyFile.ClientIds(FilePath));
    }

    [Fact]
    public void ClientIdsAreSortedByCodePointAsPythonSorts()
    {
        // U+FF21 sorts before U+1F600 by code point; by UTF-16 unit the surrogate pair (0xD83D...) would come first.
        KeyFile.Save(FilePath, "\U0001F600", App, null);
        KeyFile.Save(FilePath, "Ａ", App, null);
        KeyFile.Save(FilePath, "ab", App, null);
        KeyFile.Save(FilePath, "a", App, null);

        Assert.Equal(["a", "ab", "Ａ", "\U0001F600"], KeyFile.ClientIds(FilePath));
    }

    [Fact]
    public void AnEmptyClientsObjectHoldsNoKeysAndIsMergedInto()
    {
        Put(Doc("{}"));

        Assert.Empty(KeyFile.ClientIds(FilePath));
        Assert.Null(KeyFile.Read(FilePath, "SYNTH01"));
        Assert.False(KeyFile.Forget(FilePath, "SYNTH01"));
        KeyFile.Save(FilePath, "SYNTH01", App, null);
        Assert.Equal(["SYNTH01: app_key=" + App], Entries(FilePath));
    }

    [Fact]
    public void SavedKeysNeverShowTheKeys()
    {
        KeyFile.Save(FilePath, "SYNTH01", App, SecretKey);
        SavedKeys keys = KeyFile.Read(FilePath, "SYNTH01")!;

        Assert.Equal("SavedKeys { AppKey = ***, SecretKey = *** }", keys.ToString());
        Assert.Equal("SavedKeys { AppKey = null, SecretKey = null }", new SavedKeys(null, null).ToString());
        Assert.Equal("SavedKeys { AppKey = ***, SecretKey = null }", new SavedKeys(App, null).ToString());
        Assert.DoesNotContain(App, keys.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(SecretKey, keys.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheWriteIsPythonsJsonDumpsWithIndentTwo()
    {
        KeyFile.Save(FilePath, "Zé", "k1", null);
        KeyFile.Save(FilePath, "12345", "k2", "s2");
        KeyFile.Save(FilePath, "😀", null, "s3");
        KeyFile.Save(FilePath, "zÉ", null, "s4\u007f");
        KeyFile.Save(FilePath, "tab\tid", "q\"\\\n\r\b\f\u0001", null);
        KeyFile.Save(FilePath, "late", null, "s5");
        KeyFile.Save(FilePath, "LATE", "k5", null);

        // json.dumps({"version": 1, "clients": {...}}, indent=2): ensure_ascii escapes (lower-case hex, surrogate
        // pairs), 2-space indent, no trailing newline, a replaced entry re-added last with its saved key first.
        string expected = string.Join(
            "\n",
            "{",
            "  \"version\": 1,",
            "  \"clients\": {",
            "    \"12345\": {",
            "      \"app_key\": \"k2\",",
            "      \"secret_key\": \"s2\"",
            "    },",
            "    \"\\ud83d\\ude00\": {",
            "      \"secret_key\": \"s3\"",
            "    },",
            "    \"z\\u00c9\": {",
            "      \"app_key\": \"k1\",",
            "      \"secret_key\": \"s4\\u007f\"",
            "    },",
            "    \"tab\\tid\": {",
            "      \"app_key\": \"q\\\"\\\\\\n\\r\\b\\f\\u0001\"",
            "    },",
            "    \"LATE\": {",
            "      \"secret_key\": \"s5\",",
            "      \"app_key\": \"k5\"",
            "    }",
            "  }",
            "}");
        byte[] bytes = File.ReadAllBytes(FilePath);

        Assert.Equal(expected, Encoding.ASCII.GetString(bytes));
        Assert.All(bytes, b => Assert.True(b < 0x80));
        Assert.Equal("q\"\\\n\r\b\f\u0001", KeyFile.Read(FilePath, "TAB\tID")!.AppKey);
    }

    [Fact]
    public void ARewriteKeepsTheFileOrderOfOtherEntries()
    {
        Put(Doc("{\"b\": {\"app_key\": \"x\"}, \"12345\": {\"app_key\": \"y\"}, \"c\": {\"app_key\": \"z\"}}"));

        KeyFile.Save(FilePath, "zz", "n", null);
        Assert.Equal(["b", "12345", "c", "zz"], Clients(FilePath).Keys);

        KeyFile.Save(FilePath, "B", null, "s");
        Assert.Equal(["12345: app_key=y", "c: app_key=z", "zz: app_key=n", "B: app_key=x,secret_key=s"], Entries(FilePath));

        Assert.True(KeyFile.Forget(FilePath, "c"));
        Assert.Equal(["12345", "zz", "B"], Clients(FilePath).Keys);
    }

    [Fact]
    public void UnknownFieldsAreDroppedOnARewriteAndVersionOneMayBeWrittenAsAnyNumberEqualToOne()
    {
        Put("{\"version\": 1.0e0, \"note\": \"x\", \"clients\": {\"A\": {\"secret_key\": \"s\", \"note\": \"y\", \"app_key\": \"a\"}}}");

        Assert.Equal("a", KeyFile.Read(FilePath, "a")!.AppKey);
        KeyFile.Save(FilePath, "B", "b", null);

        Assert.Equal(["version", "clients"], Json(FilePath).Keys);
        Assert.Equal(["A: app_key=a,secret_key=s", "B: app_key=b"], Entries(FilePath));
    }

    // ---- a file written by another SDK (CRLF, case) --------------------------------------------------

    [Fact]
    public void APythonCrLfFileWithADifferentlyCasedIdIsReadMergedAndRewrittenIntact()
    {
        string python = string.Join(
            "\r\n",
            "{",
            "  \"version\": 1,",
            "  \"clients\": {",
            "    \"synth01\": {",
            "      \"app_key\": \"old-app\"",
            "    },",
            "    \"ZED\": {",
            "      \"app_key\": \"z-app\",",
            "      \"secret_key\": \"z-secret\"",
            "    },",
            "    \"Mid\": {",
            "      \"secret_key\": \"m-secret\"",
            "    }",
            "  }",
            "}",
            "");
        Put(python);

        SavedKeys? keys = KeyFile.Read(FilePath, "SYNTH01");
        Assert.NotNull(keys);
        Assert.Equal("old-app", keys.AppKey);
        Assert.Null(keys.SecretKey);
        Assert.Equal(["Mid", "ZED", "synth01"], KeyFile.ClientIds(FilePath));

        KeyFile.Save(FilePath, "SYNTH01", null, SecretKey);

        Assert.Equal(
            ["ZED: app_key=z-app,secret_key=z-secret", "Mid: secret_key=m-secret", "SYNTH01: app_key=old-app,secret_key=" + SecretKey],
            Entries(FilePath));
        Assert.Equal(["Mid", "SYNTH01", "ZED"], KeyFile.ClientIds(FilePath));
        Assert.DoesNotContain("\r", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void AFileWithAByteOrderMarkIsNotJsonAsInPython()
    {
        // Python's json.loads refuses a decoded U+FEFF; no SDK writes one.
        Put("﻿" + Doc("{\"A\": {\"app_key\": \"a\"}}"));

        KeyFileException thrown = Assert.Throws<KeyFileException>(() => KeyFile.Read(FilePath, "A"));

        Assert.Equal("the saved keys at " + FilePath + " are not valid JSON", thrown.Message);
    }

    // ---- refusals --------------------------------------------------------------------------------------

    public static TheoryData<string, string> Unusable => new()
    {
        { "not json " + App, "are not valid JSON" },
        { Doc("{\"A\": {\"app_key\": \"a\"},}"), "are not valid JSON" },
        { "[\"" + App + "\"]", "are not a saved-keys file of this SDK" },
        { "\"" + App + "\"", "are not a saved-keys file of this SDK" },
        { "{\"clients\": {}}", "are not a saved-keys file of this SDK" },
        { "{\"" + App + "\": {\"app_key\": \"" + App + "\"}}", "are not a saved-keys file of this SDK" },
        { "{\"version\": 2, \"clients\": {}}", "use a format this version of the SDK does not know" },
        { "{\"version\": \"1\", \"clients\": {}}", "use a format this version of the SDK does not know" },
        { "{\"version\": null, \"clients\": {}}", "use a format this version of the SDK does not know" },
        { "{\"version\": true, \"clients\": {}}", "use a format this version of the SDK does not know" },
        { "{\"version\": 1e999999, \"clients\": {}}", "use a format this version of the SDK does not know" },
        { "{\"version\": 1}", "are not in the expected format" },
        { "{\"version\": 1, \"clients\": null}", "are not in the expected format" },
        { Doc("[\"" + App + "\"]"), "are not in the expected format" },
        { Doc("{\"A\": \"" + App + "\"}"), "are not in the expected format" },
        { Doc("{\" \": {\"app_key\": \"" + App + "\"}}"), "are not in the expected format" },
        { Doc("{\"A\": {\"app_key\": 5, \"secret_key\": \"" + SecretKey + "\"}}"), "are not in the expected format" },
        { Doc("{\"A\": {\"app_key\": \"  \", \"secret_key\": \"" + SecretKey + "\"}}"), "are not in the expected format" },
        { Doc("{\"A\": {}}"), "are not in the expected format" },
        { Doc("{\"A\": {\"app_key\": null, \"secret_key\": null}}"), "are not in the expected format" },
        { Doc("{\"B\": {\"app_key\": \"" + App + "\"}, \"A\": {\"note\": \"" + SecretKey + "\"}}"), "are not in the expected format" },
    };

    [Theory]
    [MemberData(nameof(Unusable))]
    public void UnusableFilesAreRefusedNamingTheFileNeverItsContentAndNeverOverwritten(string text, string problem)
    {
        string path = Put(text);
        byte[] before = File.ReadAllBytes(path);
        string expected = "the saved keys at " + path + " " + problem;
        Action[] operations =
        [
            () => KeyFile.Read(path, "A"),
            () => KeyFile.ClientIds(path),
            () => KeyFile.Save(path, "A", "new-key", null),
            () => KeyFile.Forget(path, "A"),
        ];

        foreach (Action operation in operations)
        {
            KeyFileException thrown = Assert.IsType<KeyFileException>(Record.Exception(operation));
            Assert.IsAssignableFrom<ConfigurationException>(thrown);
            Assert.Equal(expected, thrown.Message);
            Assert.DoesNotContain(App, thrown.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretKey, thrown.Message, StringComparison.Ordinal);
            Assert.Null(thrown.InnerException);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(TempFiles(Dir));
    }

    [Fact]
    public void NestingDeeperThanTheParserAllowsIsNotJsonAndNotOverwritten()
    {
        string path = Put(Doc(new string('[', 20_000) + "\"" + App + "\"" + new string(']', 20_000)));
        byte[] before = File.ReadAllBytes(path);

        KeyFileException read = Assert.Throws<KeyFileException>(() => KeyFile.Read(path, "A"));
        Assert.Throws<KeyFileException>(() => KeyFile.Save(path, "A", "new-key", null));

        Assert.Equal("the saved keys at " + path + " are not valid JSON", read.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void InvalidUtf8AndAFolderCannotBeRead()
    {
        string path = Put("{}");
        File.WriteAllBytes(path, [0xFF, 0xFE, 0x00]);

        KeyFileException bytes = Assert.Throws<KeyFileException>(() => KeyFile.Read(path, "A"));
        Assert.Equal("the saved keys at " + path + " cannot be read", bytes.Message);

        string folder = Directory.CreateDirectory(Path.Join(Dir, "folder.json")).FullName;
        KeyFileException isFolder = Assert.Throws<KeyFileException>(() => KeyFile.Read(folder, "A"));
        Assert.Equal("the saved keys at " + folder + " cannot be read", isFolder.Message);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void AFileOpenToGroupOrOthersIsRefusedOnPosixAndNotOverwritten()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        string path = Put(Doc("{\"SYNTH01\": {\"app_key\": \"" + App + "\"}}"));
        File.SetUnixFileMode(path, Mode600 | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        byte[] before = File.ReadAllBytes(path);
        string message = "the saved keys at " + path
            + " has unsafe permissions (group or others can access it); delete it and log in again, or restrict it"
            + " with chmod 600";

        Assert.Equal(message, Assert.Throws<KeyFileException>(() => KeyFile.Read(path, "SYNTH01", Platform.Posix)).Message);
        Assert.Equal(message, Assert.Throws<KeyFileException>(() => KeyFile.ClientIds(path, Platform.Posix)).Message);
        Assert.Equal(
            message, Assert.Throws<KeyFileException>(() => KeyFile.Save(path, "SYNTH01", "x", null, Platform.Posix)).Message);
        Assert.Equal(message, Assert.Throws<KeyFileException>(() => KeyFile.Forget(path, "SYNTH01", Platform.Posix)).Message);
        Assert.Equal(before, File.ReadAllBytes(path));

        File.SetUnixFileMode(path, Mode600 | UnixFileMode.OtherExecute);
        Assert.Throws<KeyFileException>(() => KeyFile.Read(path, "SYNTH01", Platform.Posix));

        File.SetUnixFileMode(path, Mode600);
        Assert.Equal(App, KeyFile.Read(path, "SYNTH01", Platform.Posix)!.AppKey);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void TheWindowsRulesDoNotCheckModeBits()
    {
        // Injected Platform.Windows on a Unix host: the per-user profile folder protects the file, no mode check.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        string path = Put(Doc("{\"SYNTH01\": {\"app_key\": \"" + App + "\"}}"));
        File.SetUnixFileMode(path, Mode600 | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        Assert.Equal(App, KeyFile.Read(path, "SYNTH01", Platform.Windows)!.AppKey);
        Assert.Equal(["SYNTH01"], KeyFile.ClientIds(path, Platform.Windows));
        KeyFile.Save(path, "OTHER", "o", null, Platform.Windows);
        Assert.Equal(["SYNTH01: app_key=" + App, "OTHER: app_key=o"], Entries(path));
        Assert.True(KeyFile.Forget(path, "other", Platform.Windows));
        Assert.Equal(["SYNTH01: app_key=" + App], Entries(path));
    }

    [Fact]
    public void TheWindowsRulesWriteAndReadOnAnyHost()
    {
        string path = Path.Join(Dir, "win", KeyFile.FileName);

        KeyFile.Save(path, "SYNTH01", App, SecretKey, Platform.Windows);

        Assert.Equal(new Secret(SecretKey), KeyFile.Read(path, "synth01", Platform.Windows)!.SecretKey);
        Assert.Empty(TempFiles(Path.GetDirectoryName(path)!));
    }

    // ---- private, atomic write --------------------------------------------------------------------------

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void SaveCreatesAnOwnerOnlyFileInAnOwnerOnlyFolder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        string path = Path.Join(Dir, "new", "deeper", KeyFile.FileName);

        KeyFile.Save(path, "SYNTH01", App, SecretKey, Platform.Posix);

        Assert.Equal(Mode600, File.GetUnixFileMode(path));
        Assert.Equal(Mode700, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
        Assert.Empty(TempFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void SaveOnWindowsGivesTheFileAnOwnerOnlyAccessListWithNothingInherited()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "access lists exist only on a Windows host");
        string path = Path.Join(Dir, "new", KeyFile.FileName);

        KeyFile.Save(path, "SYNTH01", App, SecretKey, Platform.Windows);
        OwnerOnlyAcls.AssertOwnerOnly(path);
        KeyFile.Save(path, "SYNTH02", App, SecretKey, Platform.Windows); // a replace keeps it owner-only

        OwnerOnlyAcls.AssertOwnerOnly(path);
        Assert.Empty(TempFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void SaveReplacesTheFileAtomicallyRatherThanWritingIntoIt()
    {
        // A handle opened before the save still reads the old file: a new file was moved over it.
        Assert.SkipWhen(OperatingSystem.IsWindows(), "an open handle blocks a replace on Windows");
        KeyFile.Save(FilePath, "SYNTH01", App, null, Platform.Posix);
        byte[] before = File.ReadAllBytes(FilePath);
        using var old = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        KeyFile.Save(FilePath, "SYNTH01", null, SecretKey, Platform.Posix);

        using var buffer = new MemoryStream();
        old.CopyTo(buffer);
        Assert.Equal(before, buffer.ToArray());
        Assert.NotEqual(before, File.ReadAllBytes(FilePath));
        Assert.Equal(Mode600, File.GetUnixFileMode(FilePath));
        Assert.Empty(TempFiles(Dir));
    }

    [Fact]
    public void AFailureAfterTheTempWriteKeepsTheExistingFileAndLeavesNoTempFile()
    {
        KeyFile.Save(FilePath, "SYNTH01", App, null);
        byte[] before = File.ReadAllBytes(FilePath);
        string? temp = null;

        IOException thrown = Assert.Throws<IOException>(() => KeyFile.Save(
            FilePath, "SYNTH01", null, SecretKey, ProcessEnvironment.CurrentPlatform, written =>
            {
                temp = written;
                Assert.True(File.Exists(written));
                throw new IOException("injected failure");
            }));

        Assert.Equal("injected failure", thrown.Message);
        Assert.NotNull(temp);
        Assert.Matches(@"\A\.credentials\.json\.[0-9a-f]{16}\.tmp\z", Path.GetFileName(temp));
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([FilePath], Directory.EnumerateFileSystemEntries(Dir));
    }

    [Fact]
    public void AWriteFailureLeavesNoPartialFile()
    {
        // A valid name whose temp file name (".<name>.<16 hex>.tmp") is too long for the file system.
        string path = Path.Join(Dir, new string('k', 240));

        Assert.ThrowsAny<IOException>(() => KeyFile.Save(path, "SYNTH01", App, SecretKey));

        Assert.False(File.Exists(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Dir));
    }

    // ---- forget and delete -------------------------------------------------------------------------------

    [Fact]
    public void ForgetIsFalseWhenNothingIsSaved()
    {
        Assert.False(KeyFile.Forget(FilePath, "SYNTH01"));
        Assert.False(File.Exists(FilePath));
        KeyFile.Save(FilePath, "OTHER", App, null);
        byte[] before = File.ReadAllBytes(FilePath);

        Assert.False(KeyFile.Forget(FilePath, "SYNTH01"));

        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public void ForgetRemovesOneEntryIgnoringCaseAndDeletesTheFileWhenNoneIsLeft()
    {
        KeyFile.Save(FilePath, "SYNTH01", App, SecretKey);
        KeyFile.Save(FilePath, "OTHER", App, null);

        Assert.True(KeyFile.Forget(FilePath, "synth01"));
        Assert.Equal(["OTHER"], KeyFile.ClientIds(FilePath));
        Assert.True(KeyFile.Forget(FilePath, "Other"));

        Assert.False(File.Exists(FilePath));
        Assert.Empty(TempFiles(Dir));
    }

    [Fact]
    public void ForgetRemovesEveryEntrySpeltDifferently()
    {
        Put(Doc("{\"a\": {\"app_key\": \"x\"}, \"B\": {\"app_key\": \"y\"}, \"A\": {\"secret_key\": \"z\"}}"));

        Assert.Equal("x", KeyFile.Read(FilePath, "A")!.AppKey); // the first match in file order
        Assert.True(KeyFile.Forget(FilePath, "A"));

        Assert.Equal(["B: app_key=y"], Entries(FilePath));
    }

    [Fact]
    public void DeleteRemovesTheFileWhateverItHolds()
    {
        string path = Put("not json " + App);

        Assert.True(KeyFile.Delete(path));
        Assert.False(File.Exists(path));
        Assert.False(KeyFile.Delete(path));
        Assert.False(KeyFile.Delete(Path.Join(Dir, "missing-folder", KeyFile.FileName)));
    }

    [Fact]
    public void DeleteRefusesAFolder()
    {
        string folder = Directory.CreateDirectory(Path.Join(Dir, KeyFile.FileName)).FullName;

        Assert.ThrowsAny<IOException>(() => KeyFile.Delete(folder));

        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void DeleteRemovesALinkNotItsTarget()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "creating a symbolic link may need rights on Windows");
        string target = Path.Join(Dir, "elsewhere.json");
        File.WriteAllText(target, "{}");
        File.CreateSymbolicLink(FilePath, target);
        string dangling = Path.Join(Dir, "dangling", KeyFile.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(dangling)!);
        File.CreateSymbolicLink(dangling, Path.Join(Dir, "no-such-file.json"));

        Assert.True(KeyFile.Delete(FilePath));
        Assert.True(KeyFile.Delete(dangling));

        Assert.False(File.Exists(FilePath));
        Assert.True(File.Exists(target));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(dangling)!));
    }
}
