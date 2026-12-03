using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class IsolationTests : IDisposable
{
    private readonly TestEnvironment _environment = TestEnvironment.Create();

    public void Dispose() => _environment.Dispose();

    [Fact]
    public void TokenFileIsInAnEmptyTempFolder()
    {
        string? tokenFile = _environment.Get("TRADESMART_TOKEN_FILE");

        Assert.NotNull(tokenFile);
        string tempRoot = Path.GetFullPath(Path.GetTempPath());
        Assert.StartsWith(tempRoot, Path.GetFullPath(tokenFile), StringComparison.Ordinal);
        string folder = Path.GetDirectoryName(tokenFile)!;
        Assert.True(Directory.Exists(folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
    }

    [Theory]
    [InlineData("HOME")]
    [InlineData("USERPROFILE")]
    [InlineData("APPDATA")]
    [InlineData("LOCALAPPDATA")]
    [InlineData("XDG_CONFIG_HOME")]
    [InlineData("XDG_CACHE_HOME")]
    public void HomeAndAppDataFoldersAreInsideTheTempFolder(string name)
    {
        string? value = _environment.Get(name);

        Assert.NotNull(value);
        Assert.StartsWith(_environment.Root, value, StringComparison.Ordinal);
        Assert.True(Directory.Exists(value));
        Assert.Empty(Directory.EnumerateFileSystemEntries(value));
    }

    [Fact]
    public void EveryOtherTradeSmartVariableIsDropped()
    {
        string[] names = [.. _environment.Variables.Keys
            .Where(name => name.StartsWith("TRADESMART_", StringComparison.OrdinalIgnoreCase))];

        Assert.Equal(["TRADESMART_TOKEN_FILE"], names);
    }

    /// <summary>
    /// A host that does hold <c>TRADESMART_*</c> variables (any letter case, the token file included) still gives an
    /// environment with only the test's own token file; other variables are kept.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHostsTradeSmartVariablesAreDropped(bool windows)
    {
        var host = new System.Collections.Hashtable
        {
            ["TRADESMART_ACCESS_TOKEN"] = "synthetic-host-token",
            ["tradesmart_client_id"] = "SYNTH01",
            ["TRADESMART_TOKEN_FILE"] = "/host/token.json",
            ["SOME_OTHER"] = "kept",
        };
        using var environment = TestEnvironment.CreateFrom(host, null, windows ? Platform.Windows : Platform.Posix);

        string[] names = [.. environment.Variables.Keys
            .Where(name => name.StartsWith("TRADESMART_", StringComparison.OrdinalIgnoreCase))];

        Assert.Equal(["TRADESMART_TOKEN_FILE"], names);
        Assert.StartsWith(environment.Root, environment.Get("TRADESMART_TOKEN_FILE"), StringComparison.Ordinal);
        Assert.Equal("kept", environment.Get("SOME_OTHER"));
    }

    [Fact]
    public void EachEnvironmentHasItsOwnFolder()
    {
        using var other = TestEnvironment.Create();

        Assert.NotEqual(_environment.Root, other.Root);
    }

    [Fact]
    public void DisposeRemovesTheFolder()
    {
        var other = TestEnvironment.Create();
        string root = other.Root;

        other.Dispose();

        Assert.False(Directory.Exists(root));
    }
}
