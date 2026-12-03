using System.Diagnostics;
using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Errors;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// What the token file and the saved-keys file readers refuse before reading: a file that is empty or not a regular
/// file (a FIFO or a device, which is never opened, so the read cannot block), and a file over 64 KiB (never read past
/// the limit). Both files share the reader.
/// </summary>
public sealed class PrivateFileReadTests : IDisposable
{
    private const int Limit = 64 * 1024;
    private const string EmptyOrSpecial = "is empty or not a regular file";
    private const string TooLarge = "is too large (over 65536 bytes)";
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly TestEnvironment _env = TestEnvironment.Create();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void AFifoTokenFileIsRefusedWithoutWaitingForAWriter()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a FIFO exists only on a Unix host");
        string path = Fifo("token.json");

        Exception error = RefusedWithin(path, () => TokenFile.Read(path, new FakeClock(Now), Platform.Posix));

        ConfigurationException thrown = Assert.IsType<ConfigurationException>(error);
        Assert.Equal("the saved login at " + path + " " + EmptyOrSpecial + "; delete it and log in again", thrown.Message);
    }

    [Fact]
    public void AFifoKeysFileIsRefusedWithoutWaitingForAWriter()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a FIFO exists only on a Unix host");
        string path = Fifo("credentials.json");

        Exception error = RefusedWithin(path, () => KeyFile.Read(path, "A", Platform.Posix));

        KeyFileException thrown = Assert.IsType<KeyFileException>(error);
        Assert.Equal("the saved keys at " + path + " " + EmptyOrSpecial + "; delete it and log in again", thrown.Message);
    }

    [Fact]
    public void ALinkToAFifoIsRefusedWithoutWaitingForAWriter()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a FIFO exists only on a Unix host");
        string fifo = Fifo("pipe");
        string path = Path.Join(Path.GetDirectoryName(fifo)!, "token.json");
        File.CreateSymbolicLink(path, fifo);

        Exception error = RefusedWithin(fifo, () => TokenFile.Read(path, new FakeClock(Now), Platform.Posix));

        ConfigurationException thrown = Assert.IsType<ConfigurationException>(error);
        Assert.Equal("the saved login at " + path + " " + EmptyOrSpecial + "; delete it and log in again", thrown.Message);
    }

    [Fact]
    public void ADeviceIsRefusedWithoutBeingRead()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "/dev/null exists only on a Unix host");

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read("/dev/null", new FakeClock(Now), Platform.Posix));

        Assert.Contains(EmptyOrSpecial, thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEmptyFileIsRefused(bool posix)
    {
        Platform platform = posix ? Platform.Posix : Platform.Windows;
        string path = Put("token.json", "");

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now), platform));

        Assert.Contains(EmptyOrSpecial, thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATokenFileOver64KiBIsTooLarge(bool posix)
    {
        Platform platform = posix ? Platform.Posix : Platform.Windows;
        string path = Put("token.json", Padded(TokenText(), Limit + 1));

        ConfigurationException thrown =
            Assert.Throws<ConfigurationException>(() => TokenFile.Read(path, new FakeClock(Now), platform));

        Assert.Equal("the saved login at " + path + " " + TooLarge + "; delete it and log in again", thrown.Message);
        Assert.DoesNotContain(TokenFiles.Token, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AKeysFileOver64KiBIsTooLarge()
    {
        string path = Put("credentials.json", Padded("{\"version\": 1, \"clients\": {}}", Limit + 1));

        KeyFileException thrown = Assert.Throws<KeyFileException>(() => KeyFile.Read(path, "A"));

        Assert.Equal("the saved keys at " + path + " " + TooLarge + "; delete it and log in again", thrown.Message);
    }

    [Fact]
    public void ATokenFileOfExactly64KiBIsRead()
    {
        string path = Put("token.json", Padded(TokenText(), Limit));

        StoredLogin? login = TokenFile.Read(path, new FakeClock(Now));

        Assert.NotNull(login);
        Assert.Equal(TokenFiles.ClientId, login.ClientId);
    }

    private static string TokenText() =>
        "{\"client_id\": \"" + TokenFiles.ClientId + "\", \"access_token\": \"" + TokenFiles.Token
        + "\", \"issued_at\": \"2026-11-10T09:15:30+05:30\", \"expires_at\": \"2026-11-11T06:00:00+05:30\"}";

    /// <summary><paramref name="json"/> followed by spaces up to <paramref name="length"/> bytes (still valid JSON).</summary>
    private static string Padded(string json, int length) => json + new string(' ', length - Encoding.UTF8.GetByteCount(json));

    /// <summary>
    /// Runs <paramref name="read"/> on its own thread and returns what it threw within 10 seconds. A reader blocked on the
    /// FIFO fails the test and is then released by opening the FIFO for writing.
    /// </summary>
    private static Exception RefusedWithin(string fifo, Action read)
    {
        var reader = Task.Run(() => Record.Exception(read), TestContext.Current.CancellationToken);
        bool finished = reader.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (!finished)
        {
            using (new FileStream(fifo, FileMode.Open, FileAccess.Write))
            {
                // Opening the write end lets the blocked reader's open return.
            }

            Assert.Fail("the read waited on the FIFO");
        }

        return Assert.IsAssignableFrom<Exception>(reader.Result);
    }

    private string Put(string name, string text)
    {
        string path = Path.Join(_env.Root, "files", name);
        TokenFiles.WriteText(path, text);
        return path;
    }

    private string Fifo(string name)
    {
        string folder = Directory.CreateDirectory(Path.Join(_env.Root, "files")).FullName;
        string path = Path.Join(folder, name);
        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", ["-m", "600", path]) { UseShellExecute = false })!;
        mkfifo.WaitForExit();
        Assert.Equal(0, mkfifo.ExitCode);
        return path;
    }
}
