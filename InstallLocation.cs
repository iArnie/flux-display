using System.Security.AccessControl;
using System.Security.Principal;

namespace FluxDisplay;

/// <summary>
/// Checks that only Windows and administrators can change the app's files. The logon
/// task runs the app elevated without a prompt, so anyone who can replace those files
/// gets administrator rights.
/// </summary>
internal static class InstallLocation
{
    // Raw generic rights can appear in an access entry before Windows maps them.
    private const FileSystemRights GenericAll = (FileSystemRights)0x10000000;
    private const FileSystemRights GenericWrite = (FileSystemRights)0x40000000;

    /// <summary>Rights that allow a file or folder to be swapped for another.</summary>
    internal const FileSystemRights Replace = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | GenericAll;

    /// <summary>Rights that also allow its contents to be changed.</summary>
    internal const FileSystemRights Change = Replace | FileSystemRights.Write | GenericWrite;

    private static readonly SecurityIdentifier[] Trusted =
    [
        new("S-1-5-18"),     // SYSTEM
        new("S-1-5-32-544"), // Administrators
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"), // TrustedInstaller
    ];

    /// <summary>Why <paramref name="exePath"/> is unsafe to start elevated, or null if it is safe.</summary>
    public static string? FindProblem(string exePath)
    {
        var exe = new FileInfo(Path.GetFullPath(exePath));
        var folders = new List<DirectoryInfo>();
        for (var folder = exe.Directory; folder != null; folder = folder.Parent) folders.Add(folder);

        // A link's own permissions say nothing about the folder it leads to.
        foreach (var item in folders.Cast<FileSystemInfo>().Prepend(exe))
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return $"{item.FullName} is a link to another location.";

        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
        if (CanTamper(exe.GetAccessControl(sections), Change)) return Describe(exe);
        foreach (var folder in folders)
        {
            // Windows also looks for libraries beside the app. Higher up, adding files is
            // harmless (C:\ allows it), and a drive's root folder cannot be deleted.
            var rights = folder == folders[0] ? Change : Replace;
            if (folder.Parent == null) rights &= ~FileSystemRights.Delete;
            if (CanTamper(folder.GetAccessControl(sections), rights)) return Describe(folder);
        }
        return null;

        static string Describe(FileSystemInfo item) =>
            $"Programs without administrator rights can change {item.FullName}.";
    }

    /// <summary>True if anyone but Windows or administrators has any of <paramref name="rights"/>.</summary>
    internal static bool CanTamper(FileSystemSecurity security, FileSystemRights rights)
    {
        // Owners can always edit permissions. Deny entries are ignored, which errs on the safe side.
        if (!Trusted.Contains(security.GetOwner(typeof(SecurityIdentifier)))) return true;
        return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(rule =>
            rule.AccessControlType == AccessControlType.Allow &&
            !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) &&
            (rule.FileSystemRights & rights) != 0 &&
            !Trusted.Contains(rule.IdentityReference));
    }
}
