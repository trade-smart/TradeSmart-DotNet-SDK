using System.Runtime.Versioning;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// An existing folder of the token file or the saved keys that group or others can access, on Linux and macOS: the
/// SDK's own default folder is restricted to its owner on save (one note), any other folder is left alone with a
/// warning when group or others can write to it (they could replace the saved files), and a private folder says
/// nothing.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class TokenFolderTests : IDisposable
{
    private const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode Open = Owner | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private const string Restricted = "Restricted the folder 'tradesmart' to its owner (group or others could access it).";

    private readonly TestEnvironment _env = TestEnvironment.Create(new Dictionary<string, string?> { ["TRADESMART_TOKEN_FILE"] = null });
    private readonly List<string> _notes = [];

    private string Config => _env.Get("XDG_CONFIG_HOME")!;

    private string SdkFolder => Path.Join(Config, "tradesmart");

    public void Dispose() => _env.Dispose();

    [Fact]
    public void TheSdkFolderIsTheDefaultLocationsFolder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");

        Assert.Equal(SdkFolder, Check().SdkFolder);
    }

    [Fact]
    public void TheSdksOwnFolderOpenToOthersIsRestrictedToItsOwnerOnSave()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        Folder(SdkFolder, Open | UnixFileMode.SetGroup | UnixFileMode.StickyBit);

        TokenFile.Write(Path.Join(SdkFolder, "token.json"), Login(), Platform.Posix, folderCheck: Check());

        Assert.Equal(Owner | UnixFileMode.SetGroup | UnixFileMode.StickyBit, File.GetUnixFileMode(SdkFolder));
        Assert.Equal([Restricted], _notes);
    }

    [Fact]
    public void TheSavedKeysRestrictTheSdksOwnFolderToo()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        Folder(SdkFolder, Owner | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);

        KeyFile.Save(Path.Join(SdkFolder, KeyFile.FileName), "SYNTH01", "synth-app-1", null, Platform.Posix, folderCheck: Check());

        Assert.Equal(Owner, File.GetUnixFileMode(SdkFolder));
        Assert.Equal([Restricted], _notes);
    }

    [Fact]
    public void AnotherFolderOthersCanWriteToIsLeftAloneWithOneWarning()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        string shared = Path.Join(_env.Root, "shared");
        Folder(shared, Open);
        FolderCheck check = Check();

        TokenFile.Write(Path.Join(shared, "token.json"), Login(), Platform.Posix, folderCheck: check);
        KeyFile.Save(Path.Join(shared, KeyFile.FileName), "SYNTH01", "synth-app-1", null, Platform.Posix, folderCheck: check);

        Assert.Equal(Open, File.GetUnixFileMode(shared));
        Assert.Equal(
            [
                "Warning: group or others can write to the folder 'shared': other users of this computer could replace"
                + " the saved files; restrict it with chmod 700.",
            ],
            _notes);
    }

    [Fact]
    public void AnotherFolderOthersCanOnlyReadSaysNothing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        UnixFileMode readable = Owner | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead
            | UnixFileMode.OtherExecute;
        string home = Path.Join(_env.Root, "home-like");
        Folder(home, readable);

        TokenFile.Write(Path.Join(home, "token.json"), Login(), Platform.Posix, folderCheck: Check());

        Assert.Equal(readable, File.GetUnixFileMode(home));
        Assert.Empty(_notes);
    }

    [Fact]
    public void ALinkInPlaceOfTheSdksFolderIsNotChanged()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        string target = Path.Join(_env.Root, "elsewhere");
        Folder(target, Open);
        Directory.CreateDirectory(Config);
        Directory.CreateSymbolicLink(SdkFolder, target);

        TokenFile.Write(Path.Join(SdkFolder, "token.json"), Login(), Platform.Posix, folderCheck: Check());

        Assert.Equal(Open, File.GetUnixFileMode(target));
        Assert.Equal(
            [
                "Warning: group or others can write to the folder 'tradesmart': other users of this computer could"
                + " replace the saved files; restrict it with chmod 700.",
            ],
            _notes);
    }

    [Fact]
    public void APrivateFolderAndANewFolderSayNothing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes exist only on a Unix host");
        Folder(SdkFolder, Owner);
        string fresh = Path.Join(_env.Root, "fresh", "tradesmart");

        TokenFile.Write(Path.Join(SdkFolder, "token.json"), Login(), Platform.Posix, folderCheck: Check());
        TokenFile.Write(Path.Join(fresh, "token.json"), Login(), Platform.Posix, folderCheck: Check());

        Assert.Equal(Owner, File.GetUnixFileMode(SdkFolder));
        Assert.Equal(Owner, File.GetUnixFileMode(fresh));
        Assert.Empty(_notes);
    }

    private static StoredLogin Login()
    {
        var issued = new DateTimeOffset(2026, 11, 10, 9, 15, 30, new TimeSpan(5, 30, 0));
        return new StoredLogin(TokenFiles.ClientId, new Secret(TokenFiles.Token), issued, issued.AddHours(20));
    }

    private static void Folder(string path, UnixFileMode mode)
    {
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, mode);
    }

    private FolderCheck Check() => TokenFile.FolderCheckFor(_env, _notes.Add);
}
