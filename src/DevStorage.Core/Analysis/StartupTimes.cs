using System.Globalization;
using System.Xml.Linq;

namespace DevStorage.Core.Analysis;

/// <summary>What Windows itself said slowed one start: a program, driver, service or device.</summary>
public enum SlowStartKind { App, Driver, Service, Other }

/// <summary>One thing Windows recorded as slowing startup, added up over the starts read.</summary>
public sealed record SlowStarter(string Name, SlowStartKind Kind, long DelayMs, int Times);

/// <summary>The most recent start Windows timed, and what slowed starts most.</summary>
public sealed record StartupTiming(DateTime? LastBootUtc, long? LastBootMs, long? MainPathMs, long? AfterSignInMs, IReadOnlyList<SlowStarter> Slowest);

/// <summary>
/// Windows' own startup timing (Diagnostics-Performance log): event 100 is how long a start took,
/// 101 to 110 what slowed it, with Windows' own measured delay. Reading the log needs an administrator,
/// so the window asks once and the file is parsed here. Nothing is guessed: if Windows recorded
/// nothing (or the log is off), nothing is shown.
/// </summary>
public static class StartupTimes
{
    public const string Log = "Microsoft-Windows-Diagnostics-Performance/Operational";

    /// <summary>The command an administrator runs to export the log to a file.</summary>
    public static string ExportCommand(string file) =>
        $"/s /c \"wevtutil qe {Log} /c:200 /rd:true /f:xml \"/q:*[System[(EventID>=100 and EventID<=110)]]\" > \"{file}\"\"";

    public static StartupTiming Parse(string xml, int top = 8)
    {
        XElement root;
        try { root = XElement.Parse("<Events>" + StripDeclarations(xml) + "</Events>"); }
        catch (System.Xml.XmlException) { return new StartupTiming(null, null, null, null, []); }

        DateTime? lastUtc = null; long? boot = null, main = null, post = null;
        var delays = new Dictionary<(string, SlowStartKind), (long Ms, int Times)>();
        foreach (var e in root.Elements().Where(x => x.Name.LocalName == "Event"))
        {
            var id = (int?)Child(e, "System", "EventID") ?? 0;
            var data = e.Descendants().Where(x => x.Name.LocalName == "Data" && x.Attribute("Name") is not null)
                .GroupBy(x => x.Attribute("Name")!.Value).ToDictionary(g => g.Key, g => g.First().Value);
            if (id == 100)
            {
                var when = Child(e, "System", "TimeCreated")?.Attribute("SystemTime")?.Value;
                var at = DateTime.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : (DateTime?)null;
                if (lastUtc is null || (at is { } a && a > lastUtc))
                {
                    lastUtc = at; boot = Ms(data, "BootTime"); main = Ms(data, "MainPathBootTime"); post = Ms(data, "BootPostBootTime");
                }
            }
            else if (id is >= 101 and <= 110 && Ms(data, "DegradationTime") is long delay && delay > 0)
            {
                var name = Pick(data, "FriendlyName") ?? Pick(data, "Name") ?? Pick(data, "FileName");
                if (name is null) continue;
                var kind = id switch { 101 => SlowStartKind.App, 102 => SlowStartKind.Driver, 103 => SlowStartKind.Service, _ => SlowStartKind.Other };
                var key = (name, kind);
                var (ms, times) = delays.GetValueOrDefault(key);
                delays[key] = (ms + delay, times + 1);
            }
        }
        var slowest = delays.Select(d => new SlowStarter(d.Key.Item1, d.Key.Item2, d.Value.Ms, d.Value.Times))
            .OrderByDescending(s => s.DelayMs).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Take(top).ToList();
        return new StartupTiming(lastUtc, boot, main, post, slowest);
    }

    private static XElement? Child(XElement e, params string[] path)
    {
        XElement? cur = e;
        foreach (var p in path) cur = cur?.Elements().FirstOrDefault(x => x.Name.LocalName == p);
        return cur;
    }

    private static long? Ms(Dictionary<string, string> d, string key) =>
        d.TryGetValue(key, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string? Pick(Dictionary<string, string> d, string key) =>
        d.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    private static string StripDeclarations(string xml) =>
        System.Text.RegularExpressions.Regex.Replace(xml, @"<\?xml[^>]*\?>", "");
}
