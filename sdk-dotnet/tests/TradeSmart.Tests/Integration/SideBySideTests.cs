using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Integration;

/// <summary>A production client and a sandbox client in one process do not mix: own host, own token, own environment.</summary>
public sealed class SideBySideTests
{
    private static readonly string UserDetails = File.ReadAllText(
        Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "test-fixtures", "user_details_success.json"));

    [Fact]
    public void ProductionAndSandboxClientsSideBySide()
    {
        using var productionHarness = new ClientHarness();
        using var sandboxHarness = new ClientHarness();
        productionHarness.Transport.Reply(ScriptedReply.Ok(UserDetails));
        sandboxHarness.Transport.Reply(ScriptedReply.Ok(UserDetails));
        using TradeSmart production = productionHarness.Create(
            new TradeSmartOptions { AccessToken = "production-token-1" }, "PRODID1");
        using TradeSmart sandbox = sandboxHarness.Create(
            new TradeSmartOptions
            {
                AccessToken = "sandbox-token-1",
                Config = new ClientConfig { Environment = TradeSmartEnvironment.Sandbox },
            },
            "SANDID1");

        _ = production.Profile(TestContext.Current.CancellationToken);
        _ = sandbox.Profile(TestContext.Current.CancellationToken);

        Assert.Equal(TradeSmartEnvironment.Production, production.Environment);
        Assert.Equal(TradeSmartEnvironment.Sandbox, sandbox.Environment);
        PreparedRequest seenByProduction = Assert.Single(productionHarness.Transport.Requests);
        PreparedRequest seenBySandbox = Assert.Single(sandboxHarness.Transport.Requests);
        Assert.StartsWith(ClientConfig.Default.BaseUrl, seenByProduction.Uri.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(ClientConfig.SandboxBaseUrl, seenBySandbox.Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal("Bearer production-token-1", seenByProduction.Headers["Authorization"]);
        Assert.Equal("Bearer sandbox-token-1", seenBySandbox.Headers["Authorization"]);
    }
}
