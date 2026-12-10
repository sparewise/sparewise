using System.Globalization;
using System.Text;

namespace DevStorage.Core.Engine;

/// <summary>
/// The fleet summary as CSV for Excel and Power BI: one row per machine, fixed columns, invariant
/// numbers (bytes as whole numbers, shares as 0..1, dates as ISO 8601 UTC), a UTF-8 byte order mark
/// so Excel opens it as UTF-8, and alerts joined with " | " in one cell. Columns only ever get added.
/// </summary>
public static class FleetReportCsv
{
    public static readonly string[] Columns =
    [
        "Machine", "ReportedUtc", "Stale", "Drive", "TotalBytes", "FreeBytes", "FreeShare", "UsedShare",
        "DaysUntilFull", "CouldFreeBytes", "AlertCount", "Alerts", "NeedsAttention", "Version"
    ];

    public static string Render(IReadOnlyList<StatusReports.Row> rows)
    {
        var sb = new StringBuilder();
        sb.Append('﻿');
        sb.AppendLine(string.Join(",", Columns));
        foreach (var r in rows)
        {
            var attention = r.Stale || r.Alerts.Count > 0 || r.FreeShare < 0.10 || r.DaysUntilFull is < 30;
            string[] cells =
            [
                Quote(r.Machine),
                r.Utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                r.Stale ? "true" : "false",
                Quote(r.Drive),
                r.TotalBytes.ToString(CultureInfo.InvariantCulture),
                r.FreeBytes.ToString(CultureInfo.InvariantCulture),
                r.FreeShare.ToString("0.0000", CultureInfo.InvariantCulture),
                (1 - r.FreeShare).ToString("0.0000", CultureInfo.InvariantCulture),
                r.DaysUntilFull is { } d ? d.ToString("0", CultureInfo.InvariantCulture) : "",
                r.CouldFreeBytes.ToString(CultureInfo.InvariantCulture),
                r.Alerts.Count.ToString(CultureInfo.InvariantCulture),
                Quote(string.Join(" | ", r.Alerts)),
                attention ? "true" : "false",
                StatusReports.ParseVersion(r.Version)?.ToString() ?? ""
            ];
            sb.AppendLine(string.Join(",", cells));
        }
        return sb.ToString();
    }

    /// <summary>RFC 4180 quoting; a leading =, +, - or @ is prefixed with an apostrophe so a spreadsheet never runs it as a formula.</summary>
    private static string Quote(string s)
    {
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@') s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
