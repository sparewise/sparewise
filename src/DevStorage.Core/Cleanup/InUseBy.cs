using System.Runtime.InteropServices;

namespace DevStorage.Core.Cleanup;

/// <summary>
/// Which programs hold files open, asked of Windows' Restart Manager: the same API Windows itself uses to say
/// "close Microsoft Edge to continue". No administrator rights are needed for the person's own programs. Used
/// only to name the program in a message after a step left files in place; it never closes anything.
/// </summary>
public static class InUseBy
{
    /// <summary>The Restart Manager is asked about at most this many files: enough to name the program, quick to answer.</summary>
    public const int MaxFiles = 300;

    /// <summary>The names of the programs holding any of these files, as Windows shows them ("Microsoft Edge"); empty when none or unknown.</summary>
    public static IReadOnlyList<string> Programs(IEnumerable<string> files)
    {
        if (!OperatingSystem.IsWindows()) return [];
        var list = files.Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToArray();
        if (list.Length == 0) return [];

        var key = new char[CchRmSessionKey + 1];
        if (RmStartSession(out var session, 0, key) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)list.Length, list, 0, null, 0, null) != 0) return [];

            uint needed = 0, count = 0, reasons = 0;
            var result = RmGetList(session, out needed, ref count, null, ref reasons);
            if (result != ErrorMoreData && result != 0) return [];
            if (needed == 0) return [];

            var info = new RmProcessInfo[needed];
            count = needed;
            if (RmGetList(session, out needed, ref count, info, ref reasons) != 0) return [];

            return info.Take((int)count)
                .Select(p => string.IsNullOrWhiteSpace(p.strAppName) ? ProcessName(p.Process.dwProcessId) : p.strAppName.Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return []; }
        finally { RmEndSession(session); }
    }

    /// <summary>Files still inside a folder after a step left some behind, the ones to ask about; read as a listing only.</summary>
    public static IEnumerable<string> FilesLeftIn(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).Take(MaxFiles).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string ProcessName(int id)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(id); return p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; }
    }

    private const int CchRmSessionKey = 32;
    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    // Classic DllImport, as elsewhere here: the structs carry fixed strings that generated marshalling would need unsafe code for.
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, char[] strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, RmUniqueProcess[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RmProcessInfo[]? rgAffectedApps, ref uint lpdwRebootReasons);
}
