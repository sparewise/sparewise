using System.Globalization;
using System.Text.Json;

namespace DevStorage.Core.Engine;

/// <summary>
/// When autopilot may run: free space under the policy's floor, the policy allowing unattended reversible changes,
/// and at most once a day. The last run is kept on disk, so a notification-area copy restarted (sign-in, update,
/// crash) cannot run it again the same day. The tray checks this every minute from the free-space figure it reads
/// for its tooltip, so a drive that drops under the floor at 10:00 is handled at 10:01, not at the next
/// six-hourly scan.
/// </summary>
public static class AutopilotSchedule
{
    public static readonly TimeSpan AtMostEvery = TimeSpan.FromDays(1);

    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "autopilot.json");

    /// <summary>
    /// True when an autopilot attempt is due now. The same rules the run itself applies (<see cref="Autopilot.RunUnattended"/>),
    /// so a check that says no costs nothing more than this call: no scan, no policy warning, no disk work.
    /// A managed policy is already folded into <paramref name="policy"/> by <see cref="PolicyFile.Inspect(string)"/>.
    /// </summary>
    public static bool IsDue(long freeBytes, Policy policy, DateTime? lastRunUtc, DateTime nowUtc) =>
        policy.AutopilotFloorBytes > 0 &&
        policy.AllowUnattendedReversible &&
        freeBytes < policy.AutopilotFloorBytes &&
        (lastRunUtc is null || nowUtc - lastRunUtc.Value >= AtMostEvery);

    /// <summary>The last attempt (whether or not anything was shrunk), or null when there was none or the file is unreadable.</summary>
    public static DateTime? ReadLastRunUtc(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            return doc.RootElement.TryGetProperty("lastRunUtc", out var v) && v.ValueKind == JsonValueKind.String &&
                   DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)
                ? when.ToUniversalTime()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Records an attempt. Written whole or not at all, as the window and the tray can both be running.</summary>
    public static void MarkRun(DateTime nowUtc, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            OwnDataFile.WriteAtomic(path, "{\"lastRunUtc\":\"" + nowUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "\"}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
