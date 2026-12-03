using System.Globalization;
using System.Text;
using TradeSmartOnline.Sdk.Core.Auth;
using TradeSmartOnline.Sdk.Core.Json;
using TradeSmartOnline.Sdk.Core.Transport;
using TradeSmartOnline.Sdk.Enums;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Conformance;

/// <summary>
/// Every case of <c>script_master_freshness.json</c> (contract §8.2), through the real client's
/// <c>DownloadInstruments(NSE)</c> in the blocking and the async form: the in-memory transport answers the requests in
/// turn, the clock is pinned to <c>input.now</c> and the cached file and its <c>.checked</c> sidecar live in the
/// environment's cache folder. Checked: each request's <c>If-Modified-Since</c>, whether the file was downloaded or
/// kept, its modification time, the sidecar text, the error and the WARNING lines.
/// </summary>
public sealed class ScriptMasterFreshnessVectorsTests
{
    private const string File = "script_master_freshness.json";
    private const string OldContent = "Exchange,Token\nNSE,OLD\n";
    private const string NewContent = "Exchange,Token\nNSE,NEW\n";

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (VectorCase c in VectorFiles.Load(File).Cases)
        {
            data.Add(c.Name, false);
            data.Add(c.Name, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Vector(string name, bool useAsync)
    {
        VectorCase vector = VectorFiles.Load(File).Cases.Single(c => c.Name == name);
        var input = (OrderedMap)vector.Input!;
        var expected = (OrderedMap)vector.Expected!;
        using var harness = new ClientHarness(Instant(input["now"]));
        string folder = DefaultFolder(harness.Environment);
        string path = Path.Combine(folder, "NSE_symbols.txt");
        string sidecar = path + ".checked";
        Directory.CreateDirectory(folder);
        if (input["file_mtime"] is string mtime)
        {
            System.IO.File.WriteAllText(path, OldContent);
            System.IO.File.SetLastWriteTimeUtc(path, Instant(mtime).UtcDateTime);
        }

        if (input["checked"] is string checkedText)
        {
            System.IO.File.WriteAllText(sidecar, checkedText);
        }

        var responses = (IReadOnlyList<object?>)input["responses"]!;
        var deletes = new List<bool>();
        foreach (OrderedMap response in responses.Cast<OrderedMap>())
        {
            harness.Transport.Reply(Reply(response));
            deletes.Add(response.TryGetValue("delete_file", out object? delete) && delete is true);
        }

        // delete_file removes the cached file before the answer comes back.
        int sent = 0;
        harness.Transport.AfterSent = () =>
        {
            if (deletes[sent++])
            {
                System.IO.File.Delete(path);
            }
        };

        using TradeSmart client = harness.Create();
        bool force = (bool)input["force"]!;
        var parameters = new Params.DownloadInstrumentsParams { Force = force };
        string? result = null;
        Exception? error = useAsync
            ? await Record.ExceptionAsync(async () =>
                result = await client.DownloadInstrumentsAsync(Exchange.NSE, parameters, TestContext.Current.CancellationToken))
            : Record.Exception(() => result = client.DownloadInstruments(Exchange.NSE, parameters, TestContext.Current.CancellationToken));

        // Requests: one If-Modified-Since (or none: a full download) each.
        var wantRequests = (IReadOnlyList<object?>)expected["requests"]!;
        IReadOnlyList<PreparedRequest> requests = harness.Transport.Requests;
        Assert.Equal(wantRequests.Count, requests.Count);
        for (int i = 0; i < requests.Count; i++)
        {
            var want = (OrderedMap)wantRequests[i]!;
            Assert.Equal(want["if_modified_since"] as string, requests[i].Headers.GetValueOrDefault("If-Modified-Since"));
            Assert.Null(requests[i].Body);
            Assert.Equal("/NSE_symbols.txt.zip", requests[i].Uri.AbsolutePath);
            Assert.False(requests[i].Headers.ContainsKey("Authorization"));
        }

        if (expected.TryGetValue("error", out object? errorName))
        {
            Assert.NotNull(error);
            Assert.Equal((string)errorName!, VectorCalls.ErrorName(error));
        }
        else
        {
            Assert.Null(error);
            Assert.Equal(path, result);
            string content = System.IO.File.ReadAllText(path);
            Assert.Equal((string)expected["file"]! == "downloaded" ? NewContent : OldContent, content);
            Assert.Equal(
                Instant(expected["file_mtime"]).UtcDateTime, System.IO.File.GetLastWriteTimeUtc(path));
        }

        string? wantChecked = expected["checked"] as string;
        Assert.Equal(wantChecked, System.IO.File.Exists(sidecar) ? System.IO.File.ReadAllText(sidecar) : null);
        Assert.Equal(
            int.Parse(((JsonNumber)expected["warnings"]!).Text, CultureInfo.InvariantCulture),
            harness.InstrumentsWarnings.Count);
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    /// <summary>The default cache folder (as the JavaScript and Java SDKs), computed here independently of the SDK.</summary>
    internal static string DefaultFolder(TestEnvironment environment) =>
        environment.Platform == Platform.Windows
            ? Path.Combine(environment.Get("LOCALAPPDATA")!, "tradesmart", "Cache")
            : Path.Combine(environment.Get("XDG_CACHE_HOME")!, "tradesmart");

    private static DateTimeOffset Instant(object? text) =>
        DateTimeOffset.Parse((string)text!, CultureInfo.InvariantCulture, DateTimeStyles.None);

    private static ScriptedReply Reply(OrderedMap response)
    {
        if (response.TryGetValue("failure", out object? failure))
        {
            return ScriptedReply.Failing((string)failure!);
        }

        int status = int.Parse(((JsonNumber)response["status"]!).Text, CultureInfo.InvariantCulture);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (response.TryGetValue("last_modified", out object? lastModified))
        {
            headers["Last-Modified"] = (string)lastModified!;
        }

        return status == 200
            ? ScriptedReply.Binary(200, ZipFiles.Of(("NSE_symbols.txt", NewContent)), headers)
            : ScriptedReply.Binary(status, Encoding.UTF8.GetBytes(status >= 400 ? "{\"emsg\":\"synthetic\"}" : ""), headers);
    }
}
