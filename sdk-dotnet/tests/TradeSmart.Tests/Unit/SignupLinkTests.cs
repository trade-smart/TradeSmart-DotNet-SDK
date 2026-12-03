using System.Text.RegularExpressions;
using System.Xml.Linq;
using TradeSmartOnline.Sdk.Core;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The "open an account" link: one tagged URL per place it is shown (the package README, the repository README, the
/// getting-started page, the public repository's API access page, the package's project URL, the login command), all
/// built from <see cref="SignupLink"/>, and never inside an exception message or a log line.
/// </summary>
public sealed partial class SignupLinkTests
{
    [GeneratedRegex(@"https://signup\.tradesmartonline\.in/[^\s)""'<>\]]*")]
    private static partial Regex SignupUrl();

    private static string Sdk(string relative) => Path.Combine(RepoPaths.SdkRoot, relative);

    [Fact]
    public void TheUrlCarriesTheDotNetTagsInTheSharedOrder()
    {
        Assert.Equal(
            "https://signup.tradesmartonline.in/?utm_source=DotNetSDK&utm_medium=Organic"
            + "&utm_campaign=SDK_Open_Demat&utm_content=registry&channel=Organic&platform=web",
            SignupLink.Url("registry"));
    }

    [Fact]
    public void TheKnownPlacesAreExactlyTheDocumentedOnes()
    {
        Assert.Equal(
            ["api_access", "cli", "getting_started", "readme", "registry", "registry_sidebar"],
            SignupLink.Places.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AnUnknownPlaceIsRefused()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => SignupLink.Url("readmee"));
        Assert.Contains("readmee", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("README.md", "registry")]
    [InlineData("repo-root/README.md", "readme")]
    [InlineData("docs/getting-started.md", "getting_started")]
    [InlineData("repo-root/docs/api-access.md", "api_access")]
    public void EachPageCarriesOnlyItsOwnTaggedLink(string file, string place)
    {
        string text = File.ReadAllText(Sdk(file));
        string[] found = [.. SignupUrl().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal)];
        Assert.Equal([SignupLink.Url(place)], found);
    }

    [Fact]
    public void ThePackageProjectUrlIsTheRegistrySidebarLink()
    {
        var project = XDocument.Load(Sdk("src/TradeSmart/TradeSmart.csproj"));
        string[] urls = [.. project.Descendants("PackageProjectUrl").Select(e => e.Value)];
        Assert.Equal([SignupLink.Url("registry_sidebar")], urls);
    }

    /// <summary>
    /// The login command (<c>dnx TradeSmart.Tool login</c>) shows the <c>cli</c> link, built from
    /// <see cref="SignupLink"/>, and no other place's; the tool package itself carries no link.
    /// </summary>
    [Fact]
    public void TheLoginCommandShowsOnlyTheCliLink()
    {
        string login = File.ReadAllText(Sdk("src/TradeSmart/Core/Cli/Login.cs"));
        string[] places = [.. SignupPlace().Matches(login).Select(m => m.Groups["place"].Value)];
        Assert.Equal(["cli"], places);
        Assert.DoesNotContain("signup.tradesmartonline", login, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "signup.tradesmartonline",
            File.ReadAllText(Sdk("src/TradeSmart.Tool/TradeSmart.Tool.csproj")),
            StringComparison.Ordinal);
    }

    /// <summary>Every known place shows its link somewhere: a page, the project URL or the login command.</summary>
    [Fact]
    public void EveryKnownPlaceIsUsed()
    {
        string pages = string.Concat(
            ((string[])["README.md", "repo-root/README.md", "repo-root/docs/api-access.md", "docs/getting-started.md", "src/TradeSmart/TradeSmart.csproj"])
            .Select(file => File.ReadAllText(Sdk(file))));
        string login = File.ReadAllText(Sdk("src/TradeSmart/Core/Cli/Login.cs"));
        string[] unused = [.. SignupLink.Places.Where(place =>
            !pages.Contains(SignupLink.Url(place).Replace("&", "&amp;", StringComparison.Ordinal), StringComparison.Ordinal)
            && !pages.Contains(SignupLink.Url(place), StringComparison.Ordinal)
            && !login.Contains("SignupLink.Url(\"" + place + "\")", StringComparison.Ordinal))];
        Assert.Empty(unused);
    }

    [GeneratedRegex(@"SignupLink\.Url\(""(?<place>[a-z_]+)""\)")]
    private static partial Regex SignupPlace();

    [Fact]
    public void NoOtherPublicTextCarriesTheLink()
    {
        string[] allowed = ["README.md", "repo-root/README.md", "repo-root/docs/api-access.md", "docs/getting-started.md", "src/TradeSmart/TradeSmart.csproj"];
        List<string> offenders = [];
        foreach (string file in PublicText.Files())
        {
            string relative = PublicText.Relative(file);
            if (allowed.Contains(relative, StringComparer.Ordinal)
                || relative == "src/TradeSmart/Core/SignupLink.cs"
                || relative == "tests/TradeSmart.Tests/Unit/SignupLinkTests.cs")
            {
                continue;
            }

            if (PublicText.IsText(file) && File.ReadAllText(file).Contains("signup.tradesmartonline", StringComparison.Ordinal))
            {
                offenders.Add(relative);
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>
    /// Library code never names the link or its builder outside <c>SignupLink.cs</c> and the login command, the one
    /// runtime place that shows it (to a newcomer, on standard output): it can never reach an exception message or a log
    /// line.
    /// </summary>
    [Fact]
    public void NoExceptionMessageOrLogLineCarriesTheLink()
    {
        string library = Sdk("src/TradeSmart");
        string[] sources = [.. Directory.EnumerateFiles(library, "*.cs", SearchOption.AllDirectories)
            .Where(f => !PublicText.Relative(f).Contains("/obj/", StringComparison.Ordinal)
                && !PublicText.Relative(f).Contains("/bin/", StringComparison.Ordinal))];
        Assert.NotEmpty(sources);
        List<string> offenders = [];
        foreach (string file in sources)
        {
            if (PublicText.Relative(file) is "src/TradeSmart/Core/SignupLink.cs" or "src/TradeSmart/Core/Cli/Login.cs")
            {
                continue;
            }

            string text = File.ReadAllText(file);
            if (text.Contains("signup.tradesmartonline", StringComparison.Ordinal)
                || text.Contains("SignupLink", StringComparison.Ordinal))
            {
                offenders.Add(PublicText.Relative(file));
            }
        }

        Assert.Empty(offenders);
    }
}
