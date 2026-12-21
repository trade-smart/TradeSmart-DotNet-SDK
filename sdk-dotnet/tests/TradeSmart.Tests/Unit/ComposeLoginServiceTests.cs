using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The Docker login service passes the environment switch and the sandbox values (contract §6.6), and nothing else in
/// <c>compose.yaml</c> does: the live suite and the shared block never see <c>TRADESMART_ENVIRONMENT</c>. A service's own
/// environment block replaces the shared one (a YAML merge is shallow), so the login service merges the shared names
/// back in. No sandbox token-file variable: a host path means nothing inside the container.
/// </summary>
public sealed class ComposeLoginServiceTests
{
    private static readonly string[] SandboxNames =
    [
        "TRADESMART_ENVIRONMENT",
        "TRADESMART_SANDBOX_CLIENT_ID",
        "TRADESMART_SANDBOX_APP_KEY",
        "TRADESMART_SANDBOX_SECRET_KEY",
        "TRADESMART_SANDBOX_ACCESS_TOKEN",
    ];

    private static string[] Compose() => File.ReadAllLines(Path.Combine(RepoPaths.SdkRoot, "compose.yaml"));

    private static bool IsCode(string line) => !line.TrimStart().StartsWith('#');

    /// <summary>The lines of the top-level or service block that starts at <paramref name="header"/>.</summary>
    private static string[] Block(string[] compose, string header, int indent)
    {
        int start = Array.IndexOf(compose, header);
        Assert.True(start >= 0, header + " not found");
        int end = start + 1;
        while (end < compose.Length
            && (compose[end].Length == 0 || !IsCode(compose[end]) || compose[end].TakeWhile(c => c == ' ').Count() > indent))
        {
            end++;
        }

        return compose[(start + 1)..end];
    }

    [Fact]
    public void TheLoginServiceMergesTheSharedNamesAndAddsTheSandboxOnes()
    {
        string[] login = [.. Block(Compose(), "  login:", 2).Where(IsCode)];
        int environment = Array.IndexOf(login, "    environment:");
        Assert.True(environment >= 0, "the login service has its own environment block");
        Assert.Equal("      <<: *env", login[environment + 1]);
        Assert.Equal(
            [.. SandboxNames.Select(name => "      " + name + ":")],
            login[(environment + 2)..(environment + 2 + SandboxNames.Length)]);
        Assert.DoesNotContain(login, line => line.Contains("TRADESMART_SANDBOX_TOKEN_FILE", StringComparison.Ordinal));
    }

    [Fact]
    public void NoOtherBlockPassesTheSandboxNames()
    {
        string[] compose = Compose();
        string[] login = Block(compose, "  login:", 2);
        int loginStart = Array.IndexOf(compose, "  login:");
        string[] outside = [.. compose[..loginStart], .. compose[(loginStart + 1 + login.Length)..]];

        foreach (string name in SandboxNames.Append("TRADESMART_SANDBOX_TOKEN_FILE"))
        {
            Assert.DoesNotContain(outside, line => IsCode(line) && line.Contains(name, StringComparison.Ordinal));
        }

        // The shared block keeps the production names and the token file, as before.
        string[] shared = Block(compose, "x-env: &env", 0);
        Assert.Contains("  TRADESMART_CLIENT_ID:", shared);
        Assert.Contains("  TRADESMART_TOKEN_FILE:", shared);
    }
}
