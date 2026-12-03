using System.Reflection;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class VersionTests
{
    [Fact]
    public void VersionIsTheReleaseVersion()
    {
        Assert.Equal("2.2.0", SdkVersion.Version);
    }

    [Fact]
    public void VersionEqualsTheProjectVersion()
    {
        string? informational = typeof(SdkVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        Assert.NotNull(informational);
        string projectVersion = informational.Split('+')[0];
        Assert.Equal(SdkVersion.Version, projectVersion);
    }
}
