using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Analysis;

/// <summary>
/// When the person last started each program themselves, as Windows records it for the Start menu's
/// "most used" list (Explorer's UserAssist key, the current user's own). It holds what was started from
/// Start, the taskbar, the desktop or File Explorer, not what Windows or an updater ran in the background,
/// so it answers "when did I last use this app" better than a file's last-access date. Read only.
/// </summary>
public static class UserAssistLaunches
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";

    /// <summary>Known folders Windows writes as a GUID at the start of a recorded path.</summary>
    private static readonly (string Guid, Environment.SpecialFolder Folder)[] KnownFolders =
    [
        ("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles),
        ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86),
        ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows),
        ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.SpecialFolder.System),
        ("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", Environment.SpecialFolder.SystemX86),
        ("{F7F1ED05-9F6D-47A2-AAAE-29D317C6F066}", Environment.SpecialFolder.CommonProgramFiles),
        // Per-user installs (LocalAppData\Programs and the like) are recorded under these.
        ("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.SpecialFolder.LocalApplicationData),
        ("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.SpecialFolder.ApplicationData),
        ("{5E6C858F-0E22-4760-9AFE-EA3317B67173}", Environment.SpecialFolder.UserProfile),
        ("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", Environment.SpecialFolder.DesktopDirectory),
        // Start menu shortcuts, the person's own and everyone's.
        ("{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}", Environment.SpecialFolder.Programs),
        ("{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}", Environment.SpecialFolder.CommonPrograms),
    ];

    /// <summary>Taskbar pins, which Windows records under their own folder ID.</summary>
    private const string UserPinnedGuid = "{9E3995AB-1F9C-4F13-B827-48B24B6C7174}";

    /// <summary>Full program path to when it was last started, newest wins. Empty when nothing can be read.</summary>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyDictionary<string, DateTime> Read()
    {
        var launches = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var shortcuts = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Root);
            if (root is null) return launches;
            foreach (var guid in root.GetSubKeyNames())
            {
                using var count = root.OpenSubKey(guid + @"\Count");
                if (count is null) continue;
                foreach (var name in count.GetValueNames())
                {
                    if (count.GetValue(name) is not byte[] data || Parse(Rot13(name), data) is not { } launch) continue;
                    var program = launch.Path;
                    // A start from a Start menu, taskbar or desktop shortcut is recorded as the shortcut.
                    if (program.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!shortcuts.TryGetValue(program, out var target))
                            shortcuts[program] = target = ShortcutTarget.Read(program);
                        if (target is null || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        program = target;
                    }
                    Add(launches, program, launch.LastRunUtc);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return launches;
    }

    /// <summary>The newest start of any program inside <paramref name="folder"/>, or null.</summary>
    public static DateTime? NewestIn(IReadOnlyDictionary<string, DateTime> launches, string folder)
    {
        var prefix = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        DateTime? newest = null;
        foreach (var (path, when) in launches)
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (newest is null || when > newest))
                newest = when;
        return newest;
    }

    /// <summary>
    /// One recorded entry: a program or shortcut path (.exe or .lnk; app IDs are left out) and, in the 72-byte
    /// record Windows 7 and later write, its last start as a FILETIME at offset 60. Zero means never recorded.
    /// </summary>
    internal static (string Path, DateTime LastRunUtc)? Parse(string name, byte[] data)
    {
        if (data.Length < 68 || !(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                  || name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))) return null;
        var path = Expand(name);
        if (path is null) return null;
        var fileTime = BitConverter.ToInt64(data, 60);
        if (fileTime <= 0) return null;
        try { return (path, DateTime.FromFileTimeUtc(fileTime)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string? Expand(string name)
    {
        foreach (var (guid, folder) in KnownFolders)
            if (name.StartsWith(guid, StringComparison.OrdinalIgnoreCase))
            {
                var root = Environment.GetFolderPath(folder);
                return root.Length == 0 ? null : root + name[guid.Length..];
            }
        if (name.StartsWith(UserPinnedGuid, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned") + name[UserPinnedGuid.Length..];
        return Path.IsPathFullyQualified(name) ? name : null;
    }

    internal static string Rot13(string s) => string.Create(s.Length, s, (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            span[i] = c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c
            };
        }
    });

    private static void Add(Dictionary<string, DateTime> launches, string path, DateTime when)
    {
        if (!launches.TryGetValue(path, out var known) || when > known) launches[path] = when;
    }
}
