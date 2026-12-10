using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Scanning;

/// <summary>Whether last-access times on this system can be believed.</summary>
public enum LastAccessAvailability
{
    /// <summary>Windows is recording them; "last used" is meaningful.</summary>
    Enabled,

    /// <summary>Turned off. Access times are frozen and must not be shown as usage.</summary>
    Disabled,

    /// <summary>Could not determine. Treated the same as disabled.</summary>
    Unknown
}

/// <summary>
/// Reports whether NTFS last-access updates are on.
///
/// This decides whether the product can say "you have not loaded this 31 GB
/// model since March" — the single most valuable sentence it could produce —
/// or must fall back to "last modified", which is far weaker: reading a model
/// never writes to it, so a model used daily looks ancient by write time.
///
/// The registry value is a bitfield:
///   bit 0 set  -> updates disabled
///   bit 1 set  -> system managed
/// Windows 10 1803 and later default to 2 (system managed, updates enabled).
/// </summary>
public static class LastAccessTracking
{
    private const string FileSystemKey = @"SYSTEM\CurrentControlSet\Control\FileSystem";
    private const string ValueName = "NtfsDisableLastAccessUpdate";

    /// <summary>
    /// Where the macOS and Linux measurement writes its probe file: the tool's
    /// own data folder, on the same disk as the home folder, which is where
    /// everything it reports lives. Settable so tests measure in a sandbox.
    /// </summary>
    public static string ProbeDirectory { get; set; } = AppPaths.DataDirectory;

    public static LastAccessAvailability Detect()
    {
        if (!OperatingSystem.IsWindows()) return Measure(ProbeDirectory);

        try
        {
            return DetectWindows();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return LastAccessAvailability.Unknown;
        }
    }

    [SupportedOSPlatform("windows")]
    private static LastAccessAvailability DetectWindows()
    {
        using var key = Registry.LocalMachine.OpenSubKey(FileSystemKey);
        if (key?.GetValue(ValueName) is not int value) return LastAccessAvailability.Unknown;

        return (value & 1) == 1
            ? LastAccessAvailability.Disabled
            : LastAccessAvailability.Enabled;
    }

    /// <summary>
    /// macOS and Linux have no single setting to read: it depends on mount
    /// options (noatime, relatime) and the filesystem. So it is measured rather
    /// than guessed. A probe file is given an access time two days old and a
    /// modified time three days old, then read once. relatime updates an access
    /// time older than a day, strictatime always does, and noatime never does,
    /// so whether it moved is the answer for this disk. The file is removed.
    /// </summary>
    public static LastAccessAvailability Measure(string directory)
    {
        var probe = Path.Combine(directory, $".atime-probe-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(probe, [1]);

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(probe, now.AddDays(-3));
            var planted = now.AddDays(-2);
            File.SetLastAccessTimeUtc(probe, planted);

            // A plain read on purpose: this is the one place that wants the
            // access time to move.
            using (var stream = new FileStream(probe, FileMode.Open, FileAccess.Read))
                _ = stream.ReadByte();

            return File.GetLastAccessTimeUtc(probe) > planted.AddHours(1)
                ? LastAccessAvailability.Enabled
                : LastAccessAvailability.Disabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return LastAccessAvailability.Unknown;
        }
        finally
        {
            try { File.Delete(probe); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The honest label for a timestamp, given what the system actually records.
    /// Never says "used" when it only knows "modified".
    /// </summary>
    public static string DescribeUsage(
        DateTime? lastAccessUtc,
        DateTime? lastWriteUtc,
        LastAccessAvailability availability,
        DateTime nowUtc,
        DateTime? largestFileAccessUtc = null)
    {
        var (when, isUsage) = EffectiveTimestamp(lastAccessUtc, lastWriteUtc, availability, largestFileAccessUtc);

        return when is { } at
            ? $"{(isUsage ? "used" : "modified")} {Age(nowUtc - at)}"
            : string.Empty;
    }

    /// <summary>
    /// The timestamp <see cref="DescribeUsage"/> reports, and whether it means
    /// "used" or only "modified". Sorting uses this too, so an ordering can never
    /// disagree with the label beside it.
    /// </summary>
    public static (DateTime? When, bool IsUsage) EffectiveTimestamp(
        DateTime? lastAccessUtc,
        DateTime? lastWriteUtc,
        LastAccessAvailability availability,
        DateTime? largestFileAccessUtc = null)
    {
        if (availability == LastAccessAvailability.Enabled)
        {
            // Prefer the largest file's access time. The newest access anywhere
            // in a tree is reset by any incidental touch — a manifest read, an
            // indexer, a lockfile — which makes 33 GB of untouched model weights
            // report as used this week. The bulk of the bytes is the real answer.
            var accessed = largestFileAccessUtc ?? lastAccessUtc;

            if (accessed is { } read)
            {
                // Writing to a file is also using it, and some files are used in
                // ways that never refresh access time: a mounted Docker or WSL
                // vhdx is written constantly while its access time goes stale.
                // Taking the later of the two errs towards "still in use", which
                // is the safe direction to be wrong in for a cleanup tool.
                var used = lastWriteUtc is { } lastWrite && lastWrite > read ? lastWrite : read;

                return (used, true);
            }
        }

        return (lastWriteUtc, false);
    }

    private static string Age(TimeSpan since) => since.TotalDays switch
    {
        < 0 => "just now",               // clock skew; never report a future date
        < 1 => "today",
        < 2 => "yesterday",
        < 30 => $"{(int)since.TotalDays} days ago",
        < 365 => DevStorage.Core.TimeAgo.Count((int)(since.TotalDays / 30), "month") + " ago",
        _ => DevStorage.Core.TimeAgo.Count((int)(since.TotalDays / 365), "year") + " ago"
    };

    /// <summary>
    /// A caveat to show beside usage figures. Backup and antivirus scans read
    /// files too, which can make something look more recently used than it is.
    /// </summary>
    public static string Caveat(LastAccessAvailability availability) => Caveat(availability, Engine.Wording.English);

    /// <summary>The caveat in the words <paramref name="say"/> gives.</summary>
    public static string Caveat(LastAccessAvailability availability, Engine.Wording.Say say) => availability switch
    {
        LastAccessAvailability.Enabled =>
            say("Usage is based on file access times, which backup and antivirus scans can also update."),
        LastAccessAvailability.Disabled =>
            OperatingSystem.IsWindows()
                ? say("Windows is not recording file access times on this system, so these dates show when files were last modified, not used.")
                : say("This disk is not recording file access times (it is probably mounted with noatime), so these dates show when files were last modified, not used."),
        _ =>
            say("File access times could not be checked, so these dates show when files were last modified, not used.")
    };
}
