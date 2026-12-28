using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Nexus.Infrastructure;

public sealed class AppPaths
{
    public string Root { get; }
    public string Database => Path.Combine(Root, "nexus.db");
    public string Journal => Path.Combine(Root, "network-journal.json");
    public string Logs => Path.Combine(Root, "logs");
    public string Backups => Path.Combine(Root, "backups");

    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NEXUS");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Backups);
    }

    /// <summary>
    /// History, keys and the rollback journal are for SYSTEM and administrators only. The folder can lie where other accounts
    /// may write, so whatever was put there before is not trusted either: links are removed, foreign files lose their own
    /// permissions, and a foreign journal is put aside, because the service would write its contents to Windows.
    /// </summary>
    /// <param name="fresh">For the first installation: a folder that somebody without administrator rights has made is moved away.</param>
    /// <returns>False when something foreign was found.</returns>
    public bool Harden(bool fresh = false)
    {
        bool clean = true;
        var root = new DirectoryInfo(Root);
        if (root.LinkTarget is not null || fresh && !Trusted(root))
        {
            clean = false;
            if (root.LinkTarget is not null) Directory.Delete(Root); // Removes the link, not its target.
            else Directory.Move(Root, $"{Root}.not-trusted-{DateTime.UtcNow:yyyyMMddHHmmss}");
            root = Directory.CreateDirectory(Root);
        }
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in Admins)
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        acl.SetOwner(Admins[1]);
        root.SetAccessControl(acl);
        if (Entries(root).Any(e => e.LinkTarget is not null || !Trusted(e)))
        {
            clean = false;
            // Owner first: an owner may always change permissions again. The Windows tool also gets into files that refuse administrators.
            Icacls(Root, "/setowner", "*S-1-5-32-544", "/T", "/C", "/L", "/Q");
            RemoveLinks(root);
            foreach (var e in root.EnumerateFileSystemInfos()) Icacls(e.FullName, "/reset", "/T", "/C", "/L", "/Q");
            RemoveLinks(root);
            if (File.Exists(Journal)) File.Move(Journal, $"{Journal}.not-trusted-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true);
        }
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Backups);
        return clean;
    }

    static readonly SecurityIdentifier[] Admins = [new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null)];
    /// <summary>Normally the administrators as well. A policy of Windows can name the user instead, and then NEXUS must not distrust its own files.</summary>
    static readonly SecurityIdentifier? NewFilesOwner = WindowsIdentity.GetCurrent().Owner;
    static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };

    /// <summary>Everything below the folder. Links are listed, but not followed.</summary>
    static IEnumerable<FileSystemInfo> Entries(DirectoryInfo folder)
    {
        foreach (var e in folder.EnumerateFileSystemInfos("*", Everything))
        {
            yield return e;
            if (e is DirectoryInfo d && d.LinkTarget is null) foreach (var x in Entries(d)) yield return x;
        }
    }
    static void RemoveLinks(DirectoryInfo root) { foreach (var e in Entries(root).Where(e => e.LinkTarget is not null).ToList()) e.Delete(); }

    /// <summary>Owned by Windows or the administrators, and without rights for anybody else beside those of the folder above.</summary>
    static bool Trusted(FileSystemInfo e)
    {
        try
        {
            FileSystemSecurity s = e is DirectoryInfo d ? d.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access) : ((FileInfo)e).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            return s.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && (Admins.Contains(owner) || owner == NewFilesOwner) && s.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().All(r => r.AccessControlType == AccessControlType.Allow && Admins.Contains(r.IdentityReference));
        }
        catch (Exception x) when (x is UnauthorizedAccessException or IOException) { return false; }
    }

    static void Icacls(params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe"), args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
    }
}
