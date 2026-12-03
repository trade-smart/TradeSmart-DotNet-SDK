using System.Text;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>
/// The files of <c>sdk-dotnet/</c> that are public (everything but build output, local test results and live
/// observations), for the scans of the documentation and the public text.
/// </summary>
internal static class PublicText
{
    /// <summary>Folders never scanned, at any depth: build output, test results, live observations, git data.</summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.Ordinal)
    {
        "bin", "obj", "TestResults", ".live-results", ".git", ".vs",
    };

    /// <summary>Every public file under <c>sdk-dotnet/</c>, sorted, skipped folders pruned.</summary>
    public static IReadOnlyList<string> Files()
    {
        List<string> files = [];
        Walk(new DirectoryInfo(RepoPaths.SdkRoot), files);
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>The path of <paramref name="file"/> relative to <c>sdk-dotnet/</c>, with forward slashes.</summary>
    public static string Relative(string file) =>
        Path.GetRelativePath(RepoPaths.SdkRoot, file).Replace('\\', '/');

    /// <summary>The file's text when it is UTF-8 without NUL characters, else <see langword="null"/> (a binary file).</summary>
    public static string? Text(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        try
        {
            string text = new UTF8Encoding(false, true).GetString(bytes);
            return text.Contains('\0', StringComparison.Ordinal) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Whether <paramref name="file"/> is UTF-8 text.</summary>
    public static bool IsText(string file) => Text(file) is not null;

    private static void Walk(DirectoryInfo folder, List<string> files)
    {
        foreach (FileInfo file in folder.EnumerateFiles())
        {
            files.Add(file.FullName);
        }

        foreach (DirectoryInfo child in folder.EnumerateDirectories())
        {
            if (!SkippedFolders.Contains(child.Name))
            {
                Walk(child, files);
            }
        }
    }
}
