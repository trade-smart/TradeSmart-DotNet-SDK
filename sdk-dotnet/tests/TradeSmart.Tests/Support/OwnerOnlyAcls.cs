using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace TradeSmartOnline.Sdk.Tests.Support;

/// <summary>Checks the owner-only access list the SDK gives its private files on Windows.</summary>
[SupportedOSPlatform("windows")]
internal static class OwnerOnlyAcls
{
    /// <summary>
    /// The file's access list is protected (nothing inherited from the folder) and holds only allow entries giving full
    /// control to this process's user and, when it differs, to the default owner of new files (an elevated process).
    /// </summary>
    public static void AssertOwnerOnly(string path)
    {
        FileSecurity security = new FileInfo(path).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected, "the access list must not inherit from the folder");
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User!;
        var allowed = new HashSet<SecurityIdentifier> { user };
        if (identity.Owner is { } owner)
        {
            allowed.Add(owner);
        }

        FileSystemAccessRule[] rules =
            [.. security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()];
        Assert.NotEmpty(rules);
        Assert.Contains(rules, rule => user.Equals(rule.IdentityReference));
        Assert.All(rules, rule =>
        {
            Assert.False(rule.IsInherited, "an inherited entry: " + rule.IdentityReference);
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.Contains((SecurityIdentifier)rule.IdentityReference, allowed);
            Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights & FileSystemRights.FullControl);
        });
    }
}
