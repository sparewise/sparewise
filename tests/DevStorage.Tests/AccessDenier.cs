using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DevStorage.Tests;

/// <summary>
/// Denies the current account one right on a sandbox folder for the length of a test, to make a move or a
/// listing fail the way a locked-down folder makes it fail in real use. Removed on Dispose, so the sandbox can
/// be deleted. Windows only; inside the sandbox only.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class AccessDenier : IDisposable
{
    private readonly string _path;
    private readonly FileSystemAccessRule _rule;
    private bool _removed;

    private AccessDenier(string path, FileSystemAccessRule rule) { _path = path; _rule = rule; }

    public static AccessDenier Deny(string path, FileSystemRights right)
    {
        if (!Path.GetFullPath(path).StartsWith(Path.Combine(Path.GetTempPath(), "DevStorage.Tests"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Access rules are only ever changed inside the test sandbox.");
        var me = WindowsIdentity.GetCurrent().User!;
        var rule = new FileSystemAccessRule(me, right, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        var info = new DirectoryInfo(path);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(rule);
        info.SetAccessControl(acl);
        return new AccessDenier(path, rule);
    }

    /// <summary>True when the denied action now fails with access denied; false when this account is not subject to the rule.</summary>
    public bool TookEffect(Action denied)
    {
        try { denied(); }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return true; }
        // The action went through: tidy anything it made.
        var probe = Path.Combine(_path, "probe");
        if (File.Exists(probe)) File.Delete(probe);
        return false;
    }

    public void Dispose()
    {
        if (_removed) return;
        _removed = true;
        var info = new DirectoryInfo(_path);
        if (!info.Exists) return;
        var acl = info.GetAccessControl();
        acl.RemoveAccessRule(_rule);
        info.SetAccessControl(acl);
    }
}
