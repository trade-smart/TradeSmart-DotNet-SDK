using System.Security.AccessControl;
using System.Security.Principal;

namespace TradeSmartOnline.Sdk.Core.Auth;

/// <summary>
/// Creates a private file on Windows (the token file's and the saved keys' temp file, as the Java SDK
/// does): the file is created with an access list of its own, protected from the folder's inherited entries, that gives
/// full control to this process's user and, when it differs, to the default owner of new files (an elevated process
/// creates files owned by the Administrators group), and nothing to anyone else. The access list is part of the create
/// call, so the file never exists with the folder's access, and a move on the same volume keeps it. On another host it
/// is an ordinary exclusive create (the Unix modes are set by the caller).
/// </summary>
internal static class OwnerOnlyFile
{
    /// <summary>Creates <paramref name="path"/> exclusively for writing, owner-only on Windows.</summary>
    /// <param name="path">The new file (must not exist).</param>
    /// <returns>The open stream (no sharing).</returns>
    /// <exception cref="IOException">The file exists or cannot be created.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be created.</exception>
    public static FileStream CreateNew(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }

        return new FileInfo(path).Create(
            FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, Security());
    }

    /// <summary>The access list: full control for this user (and the default owner), nothing inherited.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static FileSecurity Security()
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = identity.User
            ?? throw new UnauthorizedAccessException("this process's user cannot be looked up");
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        if (identity.Owner is { } owner && !owner.Equals(user))
        {
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
        }

        return security;
    }
}
