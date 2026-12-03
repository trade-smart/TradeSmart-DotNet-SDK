namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>Folders of the checked-out repository, found from the test binary's location.</summary>
internal static class RepoPaths
{
    private static readonly Lazy<string> Root = new(FindSdkRoot);

    /// <summary>The <c>sdk-dotnet</c> folder (the one holding <c>TradeSmart.slnx</c>).</summary>
    public static string SdkRoot => Root.Value;

    /// <summary>The shared conformance vectors, <c>specifications/conformance</c>.</summary>
    public static string Conformance => Path.Combine(SdkRoot, "..", "specifications", "conformance");

    private static string FindSdkRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "TradeSmart.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("TradeSmart.slnx not found above " + AppContext.BaseDirectory);
    }
}
