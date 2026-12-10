using DevStorage.Core.Scanning;

namespace DevStorage.Core.Cleanup;

public enum JunkKind { TemporaryFile, ErrorReport, CrashDump }

public sealed record JunkFile(JunkKind Kind, string Path, long Bytes, DateTime LastWriteUtc);

/// <summary>What one clean did: files moved to the Recycle Bin, and what was left (in use or changed).</summary>
public sealed record JunkCleanResult(int Moved, long MovedBytes, int Left);

/// <summary>
/// Windows junk in your own profile, cleaned file by file the way Windows' "Temporary files"
/// does: temporary files untouched for a week, Windows' error reports and app crash dumps
/// older than a day. A file in use is simply left, so cleaning never breaks a running program.
/// Everything goes to the Recycle Bin. Junk that needs an administrator (Windows Update
/// leftovers, system temp) stays with Windows' own Disk Cleanup.
/// </summary>
public static class WindowsJunk
{
    public static readonly TimeSpan TempAge = TimeSpan.FromDays(7);
    public static readonly TimeSpan ReportAge = TimeSpan.FromDays(1);

    public sealed record Roots(string Temp, string ErrorReports, string CrashDumps);

    public static Roots DefaultRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new Roots(Path.GetTempPath(), Path.Combine(local, "Microsoft", "Windows", "WER"), Path.Combine(local, "CrashDumps"));
    }

    /// <summary>
    /// When a temporary file was last touched: the later of written and created. Installers and archive
    /// tools unpack files keeping their original, often years-old, write time; the creation time says
    /// when the file arrived in Temp, so a file unpacked an hour ago is never taken for a week-old one.
    /// </summary>
    public static DateTime Touched(FileInfo file) =>
        file.CreationTimeUtc > file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc;

    public static Task<IReadOnlyList<JunkFile>> FindAsync(DateTime nowUtc, Roots? roots = null, CancellationToken ct = default) =>
        Task.Run(() => Find(nowUtc, roots, ct), ct);

    public static IReadOnlyList<JunkFile> Find(DateTime nowUtc, Roots? roots = null, CancellationToken ct = default)
    {
        roots ??= DefaultRoots();
        var found = new List<JunkFile>();
        Collect(roots.Temp, JunkKind.TemporaryFile, nowUtc - TempAge, found, ct);
        Collect(roots.ErrorReports, JunkKind.ErrorReport, nowUtc - ReportAge, found, ct);
        Collect(roots.CrashDumps, JunkKind.CrashDump, nowUtc - ReportAge, found, ct);
        return found;
    }

    private static void Collect(string root, JunkKind kind, DateTime olderThanUtc, List<JunkFile> found, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
        const FileAttributes skip = FileAttributes.ReparsePoint | FileAttributes.System | CloudPlaceholder.Attributes;

        // A developer's Temp holds hundreds of thousands of files in many separate folders; walked as one tree it
        // took 27 seconds. The root's own files here, then each folder under it, a few at a time.
        Walk(root, recurse: false);
        string[] folders;
        try
        {
            folders = new DirectoryInfo(root).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = skip })
                .Select(d => d.FullName).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        Parallel.ForEach(folders, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, f => Walk(f, recurse: true));

        void Walk(string dir, bool recurse)
        {
            var mine = new List<JunkFile>();
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = true, AttributesToSkip = skip };
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", options))
                {
                    ct.ThrowIfCancellationRequested();
                    var touched = Touched(file);
                    if (touched < olderThanUtc)
                        mine.Add(new JunkFile(kind, file.FullName, file.Length, touched));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (mine.Count > 0) lock (found) found.AddRange(mine);
        }
    }
}
