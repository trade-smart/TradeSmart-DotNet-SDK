using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using TradeSmartOnline.Sdk.Tests.Support;

namespace TradeSmartOnline.Sdk.Tests.Unit;

/// <summary>
/// The one runtime dependency: <c>TradeSmart.dll</c> references only the pinned framework
/// assemblies and <c>Microsoft.Extensions.Logging.Abstractions</c>, and the library project's package references are
/// exactly that package plus build-only analyzers (<c>PrivateAssets="all"</c>).
/// </summary>
public sealed class NoRuntimeDependencyTests
{
    /// <summary>Every assembly <c>TradeSmart.dll</c> references, by name.</summary>
    private static readonly string[] References =
    [
        "Microsoft.Extensions.Logging.Abstractions",
        "System.Collections",
        "System.Collections.Concurrent",
        "System.Collections.Immutable",
        "System.Diagnostics.Process",
        "System.IO.Compression",
        "System.IO.FileSystem.AccessControl", // the owner-only access list of the private files on Windows
        "System.Linq",
        "System.Memory",
        "System.Net.Http",
        "System.Net.Primitives",
        "System.Net.Security",
        "System.Net.Sockets", // TcpListener: the offline broker's loopback server and the login callback server
        "System.Net.WebSockets",
        "System.Net.WebSockets.Client",
        "System.Runtime",
        "System.Runtime.Numerics",
        "System.Security.AccessControl", // FileSecurity (Windows only, in the shared framework)
        "System.Security.Cryptography",
        "System.Security.Principal.Windows", // WindowsIdentity, SecurityIdentifier (Windows only, in the shared framework)
        "System.Text.Encoding.Extensions",
        "System.Text.Json",
        "System.Text.RegularExpressions",
        "System.Threading",
        "System.Threading.Channels",
        "System.Threading.Thread",
        "System.Threading.ThreadPool",
    ];

    /// <summary>
    /// The compiler's own <c>TradeSmart.dll</c> (<c>src/TradeSmart/obj/&lt;configuration&gt;/net10.0</c>), read from the
    /// file: the loaded assembly is not used, because code coverage instruments it and adds a <c>netstandard</c>
    /// reference.
    /// </summary>
    private static string CompiledLibrary()
    {
        // The test binary runs from tests/TradeSmart.Tests/bin/<configuration>/<framework>/.
        var framework = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string configuration = framework.Parent!.Name;
        return Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart", "obj", configuration, framework.Name, "TradeSmart.dll");
    }

    [Fact]
    public void TheAssemblyReferencesOnlyThePinnedAssemblies()
    {
        using var reader = new PEReader(File.OpenRead(CompiledLibrary()));
        MetadataReader metadata = reader.GetMetadataReader();
        string[] referenced = [.. metadata.AssemblyReferences
            .Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(string.Join(", ", References), string.Join(", ", referenced));
    }

    [Fact]
    public void EveryReferenceIsTheFrameworkOrTheLoggingAbstractions() =>
        Assert.All(References, name => Assert.True(
            name.StartsWith("System.", StringComparison.Ordinal) || name == "Microsoft.Extensions.Logging.Abstractions",
            name));

    [Fact]
    public void TheLibraryProjectReferencesOnlyTheLoggingPackageAtRunTime()
    {
        var project = XDocument.Load(Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart", "TradeSmart.csproj"));
        string[] runtime = [.. project.Descendants("PackageReference")
            .Where(reference => (string?)reference.Attribute("PrivateAssets") != "all")
            .Select(reference => (string)reference.Attribute("Include")!)];

        Assert.Equal(["Microsoft.Extensions.Logging.Abstractions"], runtime);
        Assert.Empty(project.Descendants("ProjectReference"));
    }

    [Fact]
    public void TheShippedLibraryHasExactlyTheThreeFriendAssemblies()
    {
        // A fourth InternalsVisibleTo would reach the NuGet package unnoticed: the friends are the test suite, the login tool and the live-order driver.
        using var reader = new PEReader(File.OpenRead(CompiledLibrary()));
        MetadataReader metadata = reader.GetMetadataReader();
        var friends = new List<string>();
        foreach (CustomAttributeHandle handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = metadata.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
            {
                continue;
            }

            MemberReference constructor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            TypeReference type = metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent);
            if (metadata.GetString(type.Name) != "InternalsVisibleToAttribute")
            {
                continue;
            }

            BlobReader value = metadata.GetBlobReader(attribute.Value);
            Assert.Equal(1, value.ReadUInt16()); // the custom attribute prolog
            friends.Add(value.ReadSerializedString()!);
        }

        Assert.Equal(
            ["TradeSmart.LiveDriver", "TradeSmart.Tests", "TradeSmart.Tool"],
            friends.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheLoginToolRollsForwardToANewerMajorRuntime()
    {
        // A framework-dependent tool built for net10.0 runs only on 10.x by default; a machine with only .NET 11
        // (or newer) must still run `dnx TradeSmart.Tool login`. package-check.sh checks the packed runtimeconfig.
        var project = XDocument.Load(Path.Combine(RepoPaths.SdkRoot, "src", "TradeSmart.Tool", "TradeSmart.Tool.csproj"));

        Assert.Equal(["Major"], project.Descendants("RollForward").Select(element => element.Value.Trim()));
    }
}
