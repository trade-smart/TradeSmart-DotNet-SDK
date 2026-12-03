namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>The shared response fixtures in <c>specifications/test-fixtures</c> (synthetic values only).</summary>
internal static class Fixtures
{
    /// <summary>The fixture folder.</summary>
    public static string Folder => Path.Combine(RepoPaths.SdkRoot, "..", "specifications", "test-fixtures");

    /// <summary>The text of <paramref name="name"/>, such as <c>place_order_success.json</c>.</summary>
    public static string Text(string name) => File.ReadAllText(Path.Combine(Folder, name));
}
