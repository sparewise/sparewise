using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;

namespace DevStorage.Core.Analysis;

/// <summary>What kind of trouble Windows recorded.</summary>
public enum StabilityKind { SystemCrash, UnexpectedShutdown, AppCrash, AppHang, UpdateFailed }

/// <summary>One thing that went wrong, as Windows logged it.</summary>
public sealed record StabilityEvent(DateTime Utc, StabilityKind Kind, string Subject);

/// <summary>The same trouble grouped: an app that crashed five times is one line with a count.</summary>
public sealed record StabilityGroup(StabilityKind Kind, string Subject, int Count, DateTime FirstUtc, DateTime LastUtc);

/// <summary>
/// Crashes, freezes, unexpected shutdowns and failed updates from the last weeks, read from the logs Windows
/// already keeps (the same records Reliability Monitor draws). Read-only, no administrator rights, nothing leaves
/// the PC. It reports what happened; it does not guess the cause.
/// </summary>
public static class StabilityTimeline
{
    /// <summary>The Windows extras row for this, in the window's words (translated there).</summary>
    public const string ItemName = "Crashes and failed updates (last 30 days)";
    public const string ItemExplanation = "What Windows recorded going wrong: blue screens, shutdowns without warning, programs that crashed or froze, and updates that failed.";
    public const string ItemRouteLabel = "Open Reliability Monitor";

    /// <summary>Events grouped by kind and subject, the most serious kinds first, then the most frequent.</summary>
    public static IReadOnlyList<StabilityGroup> Summarize(IEnumerable<StabilityEvent> events) =>
        events.GroupBy(e => (e.Kind, Subject: e.Subject.ToLowerInvariant()))
            .Select(g => new StabilityGroup(g.Key.Kind, g.First().Subject, g.Count(), g.Min(e => e.Utc), g.Max(e => e.Utc)))
            .OrderBy(g => g.Kind).ThenByDescending(g => g.Count).ThenByDescending(g => g.LastUtc)
            .ToList();

    /// <summary>The program name Windows' Application Error and Application Hang events give first ("chrome.exe").</summary>
    internal static string AppName(IReadOnlyList<object?> properties) =>
        properties.Count > 0 && properties[0] is string s && s.Length > 0 ? s : "Unknown program";

    /// <summary>
    /// An update's title in plain form: Store app updates are logged as "9PLM9XGG6VKS-OpenAI.Codex" (Store id, then
    /// the package name); the id is dropped and " (Store app)" added. Windows updates keep their own title.
    /// </summary>
    internal static string UpdateTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "A Windows update";
        var m = System.Text.RegularExpressions.Regex.Match(raw.Trim(), @"^[0-9A-Z]{12}-(.+)$");
        return m.Success ? m.Groups[1].Value + " (Store app)" : raw.Trim();
    }

    /// <summary>The last <paramref name="days"/> days from this PC's logs; empty off Windows or when a log cannot be read.</summary>
    public static IReadOnlyList<StabilityEvent> Read(int days = 30)
    {
        if (!OperatingSystem.IsWindows()) return [];
        var since = DateTime.UtcNow.AddDays(-days);
        var found = new List<StabilityEvent>();
        var ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        string Window(string providerAndIds) => $"*[System[{providerAndIds} and TimeCreated[timediff(@SystemTime) <= {ms}]]]";

        // Blue screens (the bug-check report written at the next start) and power lost without a shutdown.
        Query(found, "System", Window("Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and (EventID=1001)"), _ => (StabilityKind.SystemCrash, "Windows"));
        Query(found, "System", Window("Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41)"), _ => (StabilityKind.UnexpectedShutdown, "Windows"));
        // Programs that crashed or stopped responding.
        Query(found, "Application", Window("Provider[@Name='Application Error'] and (EventID=1000)"), r => (StabilityKind.AppCrash, AppName(Props(r))));
        Query(found, "Application", Window("Provider[@Name='Application Hang'] and (EventID=1002)"), r => (StabilityKind.AppHang, AppName(Props(r))));
        // Windows updates that failed to install (the update's title is the first value).
        Query(found, "System", Window("Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and (EventID=20)"), r =>
            (StabilityKind.UpdateFailed, UpdateTitle(Props(r) is { Count: > 1 } p ? p[1] as string : null)));
        return found.Where(e => e.Utc >= since).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<object?> Props(EventRecord r)
    {
        try { return r.Properties.Select(p => p.Value).ToList(); }
        catch (EventLogException) { return []; }
    }

    [SupportedOSPlatform("windows")]
    private static void Query(List<StabilityEvent> into, string log, string xpath, Func<EventRecord, (StabilityKind Kind, string Subject)> read)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true });
            for (var i = 0; i < 2000 && reader.ReadEvent() is { } record; i++)
                using (record)
                {
                    var (kind, subject) = read(record);
                    into.Add(new StabilityEvent((record.TimeCreated ?? DateTime.Now).ToUniversalTime(), kind, subject));
                }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            Diagnostics.AppLog.Warn($"Stability: the {log} log could not be read: {ex.Message}");
        }
    }
}
