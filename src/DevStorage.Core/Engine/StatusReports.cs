using System.Text.Json;

namespace DevStorage.Core.Engine;

/// <summary>
/// Many machines, one folder: each machine writes its status (devstorage.status/1) there as
/// MACHINE.json, on a schedule, and anyone looking after them reads one summary back. Nothing is
/// sent anywhere; the folder can be a network share, a synced folder or a device-management drop.
/// </summary>
public static class StatusReports
{
    public sealed record Row(string Machine, DateTime Utc, string Drive, long TotalBytes, long FreeBytes,
        double? DaysUntilFull, long CouldFreeBytes, IReadOnlyList<string> Alerts, bool Stale)
    {
        public double FreeShare => TotalBytes > 0 ? (double)FreeBytes / TotalBytes : 0;

        /// <summary>The Sparewise version the machine reported ("0.3.43"), or null from an older report.</summary>
        public string? Version { get; init; }
    }

    /// <summary>"0.3.43.0" or "0.3.43-test.1+abc" as a comparable version; null when it is not one.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var core = text.Split('+', '-')[0];
        return System.Version.TryParse(core, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    /// <summary>
    /// Machines on an older Sparewise than the newest one reporting to the same folder get an alert: with updates
    /// managed by the organization, this is how IT sees who has not been given the new version yet. Compared only
    /// with what the folder itself reports; nothing is looked up online.
    /// </summary>
    public static IReadOnlyList<Row> FlagOlderVersions(IReadOnlyList<Row> rows)
    {
        var newest = rows.Select(r => ParseVersion(r.Version)).Where(v => v is not null).Max();
        if (newest is null) return rows;
        return rows.Select(r => ParseVersion(r.Version) is { } v && v < newest
            ? r with { Alerts = [.. r.Alerts, $"Runs Sparewise {v}; {newest} is the newest in this folder."] }
            : r).ToList();
    }

    /// <summary>A report older than this is flagged: the machine stopped reporting.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(8);

    /// <summary>
    /// When the summary flags a machine: less free space than <see cref="FreeBelowBytes"/>, or full within
    /// <see cref="DaysUntilFullBelow"/> days. Null means that check is off. From the organization's policy
    /// (FleetAlertFreeBelowGB, FleetAlertDaysUntilFullBelow) or the command line.
    /// </summary>
    public sealed record Thresholds(long? FreeBelowBytes, double? DaysUntilFullBelow)
    {
        public static Thresholds None { get; } = new(null, null);

        public static Thresholds FromPolicy(ManagedPolicy policy) => new(
            policy.FleetAlertFreeBelowBytes is { } f and > 0 ? f : null,
            policy.FleetAlertDaysUntilFullBelow is { } d and > 0 ? d : null);

        /// <summary>The alerts these thresholds add for one machine, in plain sentences.</summary>
        public IEnumerable<string> AlertsFor(long freeBytes, double? daysUntilFull)
        {
            if (FreeBelowBytes is { } floor && freeBytes < floor)
                yield return $"Free space {Gb(freeBytes)} is below the {Gb(floor)} alert level.";
            if (DaysUntilFullBelow is { } days && daysUntilFull is { } d && d < days)
                yield return $"May be full in about {d:0} days (alert level {days:0}).";
        }

        /// <summary>"free space under 20 GB, full within 30 days", or null when nothing is set.</summary>
        public string? Describe()
        {
            var parts = new List<string>();
            if (FreeBelowBytes is { } f) parts.Add("free space under " + Gb(f));
            if (DaysUntilFullBelow is { } d) parts.Add($"full within {d:0} days");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        private static string Gb(long bytes) => (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>The file name a machine writes; only letters, digits, '-' and '_' are kept.</summary>
    public static string FileName(string machine)
    {
        var safe = new string(machine.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return (safe.Length == 0 ? "machine" : safe) + ".json";
    }

    /// <summary>
    /// One row per readable status report; anything else in the folder is ignored. <paramref name="thresholds"/>
    /// (the organization's policy when not given) add alerts to the machines' own.
    /// </summary>
    public static IReadOnlyList<Row> Read(string folder, DateTime nowUtc, Thresholds? thresholds = null)
    {
        thresholds ??= Thresholds.FromPolicy(ManagedPolicy.Current);
        var rows = new List<Row>();
        if (!Directory.Exists(folder)) return rows;
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                if (Parse(OwnDataFile.ReadText(file), nowUtc) is { } row)
                {
                    var added = thresholds.AlertsFor(row.FreeBytes, row.DaysUntilFull).ToList();
                    rows.Add(added.Count == 0 ? row : row with { Alerts = [.. row.Alerts, .. added] });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        // Most in need first: alerts, then least free space.
        return FlagOlderVersions(rows).OrderByDescending(r => r.Alerts.Count > 0 || r.Stale).ThenBy(r => r.FreeShare)
            .ThenBy(r => r.Machine, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static Row? Parse(string json, DateTime nowUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("schema", out var schema) || schema.GetString() != "devstorage.status/1")
                return null;
            var drive = r.GetProperty("drive");
            var could = r.TryGetProperty("couldFree", out var c)
                ? Long(c, "cachesThatRebuildBytes") + Long(c, "windowsJunkBytes") + Long(c, "npmToolsBytes") : 0;
            var alerts = r.TryGetProperty("alerts", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : [];
            var utc = r.GetProperty("utc").GetDateTime().ToUniversalTime();
            return new Row(
                r.GetProperty("machine").GetString() ?? "?", utc,
                drive.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Long(drive, "totalBytes"), Long(drive, "freeBytes"),
                r.TryGetProperty("daysUntilFull", out var d) && d.TryGetDouble(out var days) ? days : null,
                could, alerts, nowUtc - utc > StaleAfter)
            {
                Version = r.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.String ? ver.GetString() : null
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt64(out var x) ? x : 0;
}
