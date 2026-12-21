using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// Everything under <c>sdk-dotnet/</c> (build output and local results aside) is public: no file, and no file name,
/// names another broker, a path of the monorepo's private material, a review-ruling id, a non-production TradeSmart
/// host, or holds anything shaped like a token or key (long hex, a JWT, a private key, a long mixed-case base64 run, or
/// a long letters-and-digits run on a line naming a credential: the public export's secret shapes). The words searched
/// for are spelled in pieces so that this file passes its own scan.
/// </summary>
public sealed class PublicTextTests
{
    /// <summary>Binary files that may exist (by path); every other file must be UTF-8 text.</summary>
    private static readonly HashSet<string> BinaryAllowed = new(StringComparer.Ordinal) { "icon.png" };

    private static readonly Regex Broker = new(
        @"\b(" + string.Join('|', "zero" + "dha", "ki" + "te", "dh" + "an", "dh" + "anhq", "up" + "stox") + @")\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The monorepo's private material, as the public export lists it.</summary>
    private static readonly string[] PrivatePaths =
    [
        "inter" + "nal/", "inter" + "nal\\", "." + "superpowers", "CLA" + "UDE.md", ".cla" + "ude/", "pl" + "ot.md",
        "Master" + "_Prompt", "docs/" + "superpowers",
    ];

    /// <summary>
    /// A pointer into private material the public repository lacks: a section or the whole of the design document, and
    /// a path ending in the private folder's name (in a link, a code span or a string), the same pattern as the public
    /// export's.
    /// </summary>
    private static readonly Regex PrivateDoc = new(
        string.Join('|', @"\bdes" + "ign §", @"\bdes" + "ign spec", @"(?<![\w-])inter" + @"nal(?=[)\]`""'>])"),
        RegexOptions.IgnoreCase);

    /// <summary>
    /// A label of the plan the SDK was built by (a task number, a phase, a round of fixes, a numbered review focus),
    /// which means nothing to a reader of the public repository. A PascalCase name has no space, so a test named after
    /// a phase or a round trip never matches.
    /// </summary>
    private static readonly Regex PlanWording = new(string.Join(
        '|',
        @"\bTa" + @"sk \d+\b",
        @"(?i:\bpha" + @"se [12]b?\b)",
        @"(?i:\bfix " + "round)",
        @"(?i:\bRev" + @"iew Focus \d)"));

    /// <summary>A line break with the indentation and comment marker of the next line (a wrapped comment).</summary>
    private static readonly Regex LineBreak = new(@"[ \t]*\r?\n[ \t]*(?:(?:\*|///|//|#)[ \t]*)?");

    private static readonly Regex PrivateHost = new("kam" + "bala" + "-u" + "at", RegexOptions.IgnoreCase);

    /// <summary>
    /// The one exception (the sandbox switch): the three exact addresses of <see cref="ClientConfig.SandboxBaseUrl"/>,
    /// <see cref="ClientConfig.SandboxWsUrl"/> and <see cref="ClientConfig.SandboxAuthorizeUrl"/>, ASCII letter case ignored,
    /// with no letter, digit, <c>+</c>, <c>.</c> or <c>-</c> before the scheme. Like the public export's check, a line is
    /// clean of the host when every match lies inside one of them and each is followed by at most one <c>/</c> and an
    /// allowed ending (<see cref="EndsTheUrl"/>); anything else (another path, a bare host, the host beside an allowed URL)
    /// stays refused. The host is never written here: it is read from the constants.
    /// </summary>
    private static readonly Regex SandboxUrl = new(
        @"(?<![A-Za-z0-9+.\-])(?:"
        + string.Join(
            "|",
            new[] { ClientConfig.SandboxBaseUrl, ClientConfig.SandboxWsUrl, ClientConfig.SandboxAuthorizeUrl }
                .Select(url => AsciiCaseless(Regex.Escape(url.EndsWith('/') ? url[..^1] : url))))
        + ")/?",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Each ASCII letter of <paramref name="pattern"/> as a class of its two cases: <see cref="RegexOptions.IgnoreCase"/>
    /// folds beyond ASCII (U+212A, the Kelvin sign, matches <c>k</c>), so a look-alike would pass as a sandbox address.
    /// </summary>
    private static string AsciiCaseless(string pattern) => string.Concat(
        pattern.Select(c => char.IsAsciiLetter(c)
            ? "[" + char.ToLowerInvariant(c) + char.ToUpperInvariant(c) + "]"
            : c.ToString()));

    private const string UrlMarks = ".,;:!)]'";

    /// <summary>An internal review-ruling id, which the public export refuses.</summary>
    private static readonly Regex ProcessId = new(@"\bru" + @"lings?\s+[A-Z]\d+\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// A bare review-ruling id: an upper-case <c>R</c> and one or two digits as a whole word (case-sensitive, so
    /// <c>R2D2</c>, <c>PR12</c>, <c>R100</c> and <c>r11</c> never match).
    /// </summary>
    private static readonly Regex BareRulingId = new(@"\b" + "R" + @"\d{1,2}\b");

    private static readonly Regex Keyword = new(
        "bearer|authorization|susertoken|jkey|acc(?:ess)?[_-]?token|refresh[_-]?token|auth[_-]?token|"
        + "session[_-]?token|api[_-]?key|app[_-]?key|private[_-]?key|secret|checksum|passw(?:or)?d|credential",
        RegexOptions.IgnoreCase);

    private static readonly Regex WeakKeyword = new("token|key", RegexOptions.IgnoreCase);
    private static readonly Regex KeyedRun = new("(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{20,}");
    private static readonly Regex HexRun = new("(?<![A-Za-z0-9])[0-9A-Fa-f]{32,}(?![A-Za-z0-9])");
    private static readonly Regex B64Run = new("(?<![A-Za-z0-9+/_-])[A-Za-z0-9+/_-]{40,}={0,2}");
    private static readonly Regex Jwt = new(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}");
    private static readonly Regex PrivateKey = new("-----BEGIN [A-Z ]*PRIVATE " + "KEY-----");
    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_]*$");

    /// <summary>A Dockerfile base image pinned by digest (<c>FROM image:tag@sha256:&lt;hex&gt; [AS name]</c>).</summary>
    private static readonly Regex DockerFromDigest = new(
        @"^\s*FROM\s+[a-z0-9][a-z0-9._/-]*:[A-Za-z0-9._-]+@sha256:[0-9a-f]{64}(?:\s+AS\s+[A-Za-z0-9_.-]+)?\s*$");

    /// <summary>
    /// A package hash of a NuGet lock file (<c>"contentHash": "&lt;base64 SHA-512&gt;"</c> in a
    /// <c>packages.lock.json</c>, exactly 86 base64 characters and <c>==</c>, the length of every SHA-512): the public hash of a
    /// package on nuget.org, as the public export allows it.
    /// </summary>
    private static readonly Regex NuGetContentHash = new(@"^\s*""contentHash"":\s*""[A-Za-z0-9+/]{86}=="",?\s*$");

    [Fact]
    public void NoPublicFileNamesPrivateMaterialOrHoldsASecret()
    {
        HashSet<string> verified = VerifiedChecksums();
        IReadOnlyList<string> files = PublicText.Files();
        Assert.True(files.Count > 100, "files scanned: " + files.Count);
        List<string> problems = [];
        foreach (string file in files)
        {
            string relative = PublicText.Relative(file);
            Check(relative, "file name", relative, problems, verified, secrets: false);
            if (BinaryAllowed.Contains(relative))
            {
                continue;
            }

            string? text = PublicText.Text(file);
            if (text is null)
            {
                problems.Add(relative + ": not UTF-8 text (binary files are not allowed here)");
                continue;
            }

            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Check(relative, "line " + (i + 1), lines[i], problems, verified, secrets: true);
            }

            if (PlanLabelAcrossLines(text))
            {
                problems.Add(relative + ": uses a label of the build plan, cut by a line break");
            }
        }

        Assert.Empty(problems);
    }

    /// <summary>Each pointer into private material fires on its own (one problem per line).</summary>
    [Fact]
    public void TheScanCatchesEachPointerIntoPrivateMaterial()
    {
        HashSet<string> none = [];
        string[] lines =
        [
            "The wire enum is open (des" + "ign §7.3).",
            "as the des" + "ign spec says",
            "the master plan, pl" + "ot.md",
            "the Master" + "_Prompt brief",
            "the agent's CLA" + "UDE.md",
            "the .cla" + "ude/ folder",
            "see docs/" + "superpowers/plans",
            "the [notes](../inter" + "nal)",
            "see `inter" + "nal`",
            "string path = \"../inter" + "nal/notes.md\";",
            "string folder = \"../inter" + "nal\";",
        ];
        foreach (string line in lines)
        {
            List<string> problems = [];
            Check("x", "1", line, problems, none, true);
            Assert.True(problems.Count == 1, line + ": " + string.Join("; ", problems));
        }

        List<string> clean = [];
        Check("x", "2", "the design of the stream: one background thread", clean, none, true);
        Check("x", "3", "sdk-behaviour.md §7.3 and the contract's §9.9", clean, none, true);
        Check("x", "4", "internal sealed class CallEngine; the internal state machine", clean, none, true);
        Check("x", "5", "        \"goto if implicit in int interface inter" + "nal is lock long namespace\"", clean, none, true);
        Assert.Empty(clean);
    }

    /// <summary>Each label of the build plan fires on its own; code and ordinary prose do not.</summary>
    [Fact]
    public void TheScanCatchesEachLabelOfTheBuildPlan()
    {
        HashSet<string> none = [];
        string[] lines =
        [
            "// the read-only live suite (Ta" + "sk 19)",
            "the client methods of Ta" + "sk 10's constructor",
            "kept from the end of pha" + "se 1",
            "Greeks (Pha" + "se 2)",
            "// ---- fi" + "x round 1",
            "see Rev" + "iew Focus 4",
        ];
        foreach (string line in lines)
        {
            List<string> problems = [];
            Check("x", "1", line, problems, none, true);
            Assert.True(problems.Count == 1, line + ": " + string.Join("; ", problems));
        }

        List<string> clean = [];
        Check("x", "2", "    public void TheFixRoundTripKeepsTheBytes()", clean, none, true);
        Check("x", "3", "    public void APhase2RowIsKept()", clean, none, true);
        Check("x", "4", "a pool task 2 seconds later; a connect-phase failure", clean, none, true);
        Check("x", "5", "the two phases of a call; a task that is cancelled", clean, none, true);
        Assert.Empty(clean);

        Assert.True(PlanLabelAcrossLines("/// the callback server (Rev" + "iew\n/// Focus 4: a busy port)"));
        Assert.True(PlanLabelAcrossLines("    // kept from Ta" + "sk\n    // 19's suite"));
        Assert.False(PlanLabelAcrossLines("the steps of the task\n1. **Host**: list the files"));
        Assert.False(PlanLabelAcrossLines("/// a connect-phase\n/// failure proves nothing"));
    }

    /// <summary>Whether a label of the build plan appears once wrapped lines are joined.</summary>
    private static bool PlanLabelAcrossLines(string text) => PlanWording.IsMatch(LineBreak.Replace(text, " "));

    [Fact]
    public void TheScanCatchesEachKind()
    {
        HashSet<string> none = [];
        List<string> problems = [];
        Check("x", "1", "see " + "Ki" + "te Connect", problems, none, true);
        Check("x", "2", "../" + "inter" + "nal/notes.txt", problems, none, true);
        Check("x", "3", "https://" + "kam" + "bala-uat.example/", problems, none, true);
        Check("x", "4", "token: " + string.Concat(Enumerable.Repeat("0123456789abcdef", 4)), problems, none, true);
        Check("x", "5", "access_token=Abc123def456" + "Ghi789jkl0", problems, none, true);
        Check("x", "6", "eyJhbGciOiJIUzI1NiJ9" + ".eyJzdWIiOiIxIn0", problems, none, true);
        Check("x", "7", "an enum keeps its spelling (ru" + "ling R" + "10)", problems, none, true);
        Check("x", "8", "the ." + "superpowers folder", problems, none, true);
        Assert.Equal(8, problems.Count);

        List<string> clean = [];
        Check("x", "9", "client.PlaceOrder(parameters); // a test account only", clean, none, true);
        Check("x", "10", "AccessToken = \"test-access-token\",", clean, none, true);
        Check("x", "11", "    public void AReadIsRetriedOnA503AndAStateChangingRequestIsNot()", clean, none, true);
        Check("x", "12", "the internal state machine; an internal type", clean, none, true);
        Assert.Empty(clean);
    }

    /// <summary>A bare review-ruling id (an upper-case R and one or two digits as a word) fires; other words do not.</summary>
    [Fact]
    public void TheScanCatchesABareRulingId()
    {
        HashSet<string> none = [];
        string[] lines =
        [
            "/// on a state-changing call, never chained (R" + "11).",
            "/// the engine maps the parse failure, R" + "26). The outcome line",
            "see R" + "3 for the icon",
        ];
        foreach (string line in lines)
        {
            List<string> problems = [];
            Check("x", "1", line, problems, none, true);
            Assert.True(problems.Count == 1, line + ": " + string.Join("; ", problems));
        }

        List<string> clean = [];
        Check("x", "2", "R2D2 and AR15 and PR12 and R100", clean, none, true);
        Check("x", "3", "r11 in lower case; the R-squared value; R&D", clean, none, true);
        Check("x", "4", "never chained (contract §4.1, §13)", clean, none, true);
        Assert.Empty(clean);

        List<string> once = [];
        Check("x", "5", "an enum keeps its spelling (ru" + "ling R" + "10)", once, none, true);
        Assert.Single(once);
    }

    /// <summary>A base image pinned by digest in the Dockerfile is a public reference; nothing else is.</summary>
    [Fact]
    public void ADockerfileBaseImageDigestIsNotASecret()
    {
        HashSet<string> none = [];
        string digest = string.Concat(Enumerable.Repeat("0123456789abcdef", 4));
        List<string> clean = [];
        Check("Dockerfile", "1", "FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:" + digest + " AS dev", clean, none, true);
        Assert.Empty(clean);

        List<string> elsewhere = [];
        Check("docs/a.md", "2", "FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:" + digest, elsewhere, none, true);
        Assert.Single(elsewhere);
    }

    /// <summary>A package hash in a NuGet lock file is public; the same value on another line or in another file is not.</summary>
    [Fact]
    public void ANuGetLockFilePackageHashIsNotASecret()
    {
        HashSet<string> none = [];
        string hash = Convert.ToBase64String(SHA512.HashData(Encoding.UTF8.GetBytes("synthetic package")));
        List<string> clean = [];
        Check("src/TradeSmart/packages.lock.json", "1", "        \"contentHash\": \"" + hash + "\",", clean, none, true);
        Check("tests/TradeSmart.Tests/packages.lock.json", "2", "        \"contentHash\": \"" + hash + "\"\r", clean, none, true);
        Assert.Empty(clean);

        List<string> flagged = [];
        Check("src/TradeSmart/packages.lock.json", "3", "        \"resolved\": \"" + hash + "\",", flagged, none, true);
        Check("docs/packages.json", "4", "        \"contentHash\": \"" + hash + "\",", flagged, none, true);
        Assert.Equal(2, flagged.Count);

        // Only a SHA-512 (86 base64 characters and "==") is exempt: a value of another length is scanned as usual.
        string doubled = hash.TrimEnd('=') + hash.TrimEnd('=');
        foreach (int length in (int[])[48, 84, 88, 120])
        {
            List<string> other = [];
            Check("src/TradeSmart/packages.lock.json", "5", "        \"contentHash\": \"" + doubled[..length] + "\",", other, none, true);
            Assert.True(other.Count == 1, length + ": " + string.Join("; ", other));
        }
    }

    /// <summary>
    /// Whether <paramref name="tail"/> (the text after a sandbox URL and its optional <c>/</c>) is an allowed ending: any
    /// run of marks (<c>. , ; : ! ) ] '</c>, <c>"</c> and <c>\"</c>) followed by a stop (the end of the text, ASCII white
    /// space, a backtick, <c>&lt;</c> or <c>&gt;</c>).
    /// </summary>
    private static bool EndsTheUrl(string tail)
    {
        int i = 0;
        while (i < tail.Length)
        {
            char c = tail[i];
            if (UrlMarks.Contains(c, StringComparison.Ordinal) || c == '"')
            {
                i++;
            }
            else if (c == '\\' && i + 1 < tail.Length && tail[i + 1] == '"')
            {
                i += 2;
            }
            else
            {
                return " \t\r\n\f\v`<>".Contains(c, StringComparison.Ordinal);
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="text"/> names the private host anywhere but inside one of the sandbox URLs.</summary>
    private static bool NamesPrivateHost(string text)
    {
        var rest = new StringBuilder();
        int last = 0;
        for (Match match = SandboxUrl.Match(text); match.Success; match = match.NextMatch())
        {
            int end = match.Index + match.Length;
            if (EndsTheUrl(text[end..]))
            {
                rest.Append(text, last, match.Index - last).Append(' ');
                last = end;
            }
        }

        rest.Append(text, last, text.Length - last);
        return PrivateHost.IsMatch(rest.ToString());
    }

    /// <summary>The three sandbox addresses are the only allowed use of the private host (the switch).</summary>
    [Fact]
    public void TheSandboxAddressesAreTheOnlyAllowedUseOfThePrivateHost()
    {
        string baseUrl = ClientConfig.SandboxBaseUrl;
        string ws = ClientConfig.SandboxWsUrl;
        string authorize = ClientConfig.SandboxAuthorizeUrl;
        string host = new Uri(baseUrl).Host;
        string wsPlain = ws[..^1];
        string[] allowed =
        [
            baseUrl, baseUrl + "/", ws, wsPlain, authorize, baseUrl.ToUpperInvariant(), "see " + baseUrl + " now",
            baseUrl + "\t", "`" + baseUrl + "`", "<" + baseUrl + ">", baseUrl + ":", baseUrl + ".", baseUrl + ").",
            baseUrl + ",", baseUrl + ";", baseUrl + "!", "[" + baseUrl + "]", "\"" + baseUrl + "\"", "'" + baseUrl + "'",
            "'" + baseUrl + "';", "\\\"" + baseUrl + "\\\";", "(\"" + baseUrl + "\")", "'" + baseUrl + "'\"",
            "    public const string X = \"" + baseUrl + "\";", baseUrl + " and " + ws, baseUrl + "\r", baseUrl + ".\f",
            baseUrl + "\v and more",
        ];
        foreach (string line in allowed)
        {
            Assert.False(NamesPrivateHost(line), line);
        }

        string[] refused =
        [
            host, "see " + host, "https://" + host + "/", "https://" + host + "/NorenWClientAPIV2/PlaceOrder",
            baseUrl + "/PlaceOrder", baseUrl + "Other", baseUrl + "//", baseUrl + "?x=1", baseUrl + "#f", baseUrl + "@x",
            ws + "extra", ws + "*", authorize + "'x", "http://" + host + "/NorenWClientAPIV2",
            "https://" + host + ":8443/NorenWClientAPIV2", "https://x." + host + "/NorenWClientAPIV2", baseUrl + "\\",
            baseUrl + ";Other", baseUrl + "$x", baseUrl + "(x)", baseUrl + "..x", "'" + baseUrl + "'x",
            "'" + baseUrl + "'/PlaceOrder", "'" + baseUrl + "'.x", "\"" + baseUrl + "\".ToString()", baseUrl + "\\\"x",
            baseUrl + " " + host, "x" + baseUrl, "-" + baseUrl, "+" + baseUrl, "." + baseUrl,
            // Only ASCII letter case and ASCII white space: a look-alike letter or a Unicode space is no ending.
            "http\u017F" + baseUrl[5..], baseUrl + "\u00A0", baseUrl + "\u3000", baseUrl + "\u0085", baseUrl + "\u2028",
        ];
        foreach (string line in refused)
        {
            Assert.True(NamesPrivateHost(line), line);
        }

        List<string> problems = [];
        Check(host, "file name", host, problems, [], false);
        Assert.Single(problems);
    }

    private static void Check(
        string relative, string where, string text, List<string> problems, HashSet<string> verified, bool secrets)
    {
        if (Broker.IsMatch(text))
        {
            problems.Add(relative + " " + where + ": names another broker");
        }

        foreach (string path in PrivatePaths)
        {
            if (text.Contains(path, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(relative + " " + where + ": names a private path");
            }
        }

        if (NamesPrivateHost(text))
        {
            problems.Add(relative + " " + where + ": names a non-production host");
        }

        if (ProcessId.IsMatch(text) || BareRulingId.IsMatch(text))
        {
            problems.Add(relative + " " + where + ": names an internal process id");
        }

        if (PrivateDoc.IsMatch(text))
        {
            problems.Add(relative + " " + where + ": points into private material");
        }

        if (PlanWording.IsMatch(text))
        {
            problems.Add(relative + " " + where + ": uses a label of the build plan (say it in plain prose)");
        }

        if (secrets && SecretShape(relative, text, verified) is { } kind)
        {
            problems.Add(relative + " " + where + ": " + kind); // the value itself is never shown
        }
    }

    private static string? SecretShape(string relative, string line, HashSet<string> verified)
    {
        if (PrivateKey.IsMatch(line))
        {
            return "private key";
        }

        if ((relative == "packages.lock.json" || relative.EndsWith("/packages.lock.json", StringComparison.Ordinal))
            && NuGetContentHash.IsMatch(line.TrimEnd('\r')))
        {
            return null;
        }

        if (Jwt.IsMatch(line))
        {
            return "JWT";
        }

        bool publicHash = relative == "Dockerfile" && DockerFromDigest.IsMatch(line.TrimEnd('\r'));
        foreach (Match hex in HexRun.Matches(line))
        {
            if (!publicHash && Secret(hex.Value, verified))
            {
                return "long hex token";
            }
        }

        foreach (Match b64 in B64Run.Matches(line))
        {
            string run = b64.Value.TrimEnd('=');
            if (Secret(run, verified) && MixedCaseAndDigits(run) && !CodeOrPath(line, b64, run))
            {
                return "long base64 token";
            }
        }

        int minimum = Keyword.IsMatch(line) ? 20 : WeakKeyword.IsMatch(line) ? 32 : 0;
        if (minimum > 0)
        {
            foreach (Match run in KeyedRun.Matches(line))
            {
                if (run.Value.Length >= minimum && Secret(run.Value, verified) && LettersAndDigits(run.Value)
                    && !CodeOrPath(line, run, run.Value))
                {
                    return "token or key value";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Long PascalCase test names (<c>AReadIsRetriedOnA503AndAStateChangingRequestIsNot(</c>) and slash-separated paths
    /// of short segments are base64-shaped but are code, not secrets.
    /// </summary>
    private static bool CodeOrPath(string line, Match match, string run)
    {
        int end = match.Index + match.Length;
        if (Identifier.IsMatch(run) && end < line.Length && line[end] == '(')
        {
            return true;
        }

        return run.Contains('/', StringComparison.Ordinal) && run.Split('/').All(segment => segment.Length < 20);
    }

    private static bool Secret(string run, HashSet<string> verified) =>
        !verified.Contains(run.ToLowerInvariant()) && !TextHex(run);

    /// <summary>Hex of UTF-8 text (an encoded request body) decodes; random bytes almost never do.</summary>
    private static bool TextHex(string run)
    {
        if (run.Length % 2 != 0 || !run.All(Uri.IsHexDigit))
        {
            return false;
        }

        try
        {
            string text = new UTF8Encoding(false, true).GetString(Convert.FromHexString(run));
            return !text.Contains('\0', StringComparison.Ordinal);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool MixedCaseAndDigits(string run) =>
        run.Any(char.IsAsciiLetterLower) && run.Any(char.IsAsciiLetterUpper) && run.Any(char.IsAsciiDigit);

    private static bool LettersAndDigits(string run) => run.Any(char.IsAsciiDigit) && run.Any(char.IsAsciiLetter);

    /// <summary>The SHA-256 values of the shared checksum vectors that recompute from their input.</summary>
    private static HashSet<string> VerifiedChecksums()
    {
        HashSet<string> verified = new(StringComparer.Ordinal);
        foreach (VectorCase c in VectorFiles.Load("checksum.json").Cases)
        {
            if (c.Input is not IReadOnlyDictionary<string, object?> input
                || c.Expected is not IReadOnlyDictionary<string, object?> expected)
            {
                continue;
            }

            string joined = $"{input.GetValueOrDefault("app_key")}{input.GetValueOrDefault("secret_key")}{input.GetValueOrDefault("code")}";
            string want = Convert.ToString(expected.GetValueOrDefault("checksum"), System.Globalization.CultureInfo.InvariantCulture)!
                .ToLowerInvariant();
            string actual = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
            if (actual == want)
            {
                verified.Add(want);
            }
        }

        return verified;
    }
}
