using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

public sealed class NoConsoleTests
{
    private static readonly string[] Forbidden = ["Console.", "Debug.Write", "Trace.Write"];

    [Fact]
    public void LibrarySourcesNeverWriteToTheConsole()
    {
        string library = Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart");
        string[] sources = [.. Directory
            .EnumerateFiles(library, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(library, path))];

        Assert.NotEmpty(sources);
        string[] offenders = [.. sources
            .Select(path => (Path: path, Text: File.ReadAllText(path))) // each file read once
            .SelectMany(file => Forbidden
                .Where(word => file.Text.Contains(word, StringComparison.Ordinal))
                .Select(word => $"{Path.GetRelativePath(library, file.Path)}: {word}"))];
        Assert.Empty(offenders);
    }

    private static bool IsBuildOutput(string library, string path)
    {
        string first = Path.GetRelativePath(library, path).Split(Path.DirectorySeparatorChar)[0];
        return first is "bin" or "obj";
    }
}
