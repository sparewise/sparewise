using System.Globalization;
using System.Net;
using System.Text;

namespace DevStorage.Core.Engine;

/// <summary>
/// The fleet summary as one self-contained web page for whoever looks after the machines: totals at the top, then
/// every machine most in need first, with how full its drive is, when it may be full, what could be freed and any
/// warning. No script, no external file: it opens anywhere and can be emailed or put on an intranet as it is.
/// </summary>
public static class FleetReportHtml
{
    public static string Render(IReadOnlyList<StatusReports.Row> rows, string folder, DateTime nowUtc, StatusReports.Thresholds? thresholds = null)
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        static string Size(long b)
        {
            string[] u = ["B", "KB", "MB", "GB", "TB"];
            double v = b; var i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v.ToString(i == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + u[i];
        }

        var attention = rows.Count(r => r.Stale || r.Alerts.Count > 0 || r.FreeShare < 0.10 || r.DaysUntilFull is < 30);
        var stale = rows.Count(r => r.Stale);
        var sb = new StringBuilder();
        sb.Append("""
            <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Sparewise fleet report</title>
            <style>
            body{margin:0;font:15px/1.55 "Segoe UI",system-ui,sans-serif;color:#0f172a;background:#f5f8fc}
            .wrap{max-width:1100px;margin:0 auto;padding:32px 24px}
            h1{font-size:28px;letter-spacing:-.5px;margin:0 0 4px}.meta{color:#5b6578;font-size:13.5px}
            .tiles{display:grid;grid-template-columns:repeat(4,1fr);gap:14px;margin:24px 0}
            .tile{background:#fff;border:1px solid #e3e9f2;border-radius:14px;padding:16px 18px}
            .tile b{display:block;font-size:28px;letter-spacing:-.5px}.tile span{color:#5b6578;font-size:13.5px}
            .warn b{color:#b45309}
            table{width:100%;border-collapse:separate;border-spacing:0;background:#fff;border:1px solid #e3e9f2;border-radius:14px;overflow:hidden}
            th,td{padding:12px 14px;text-align:left;border-bottom:1px solid #e3e9f2;vertical-align:top}
            th{background:#f1f5fb;font-size:12px;letter-spacing:.6px;text-transform:uppercase;color:#5b6578}
            tr:last-child td{border-bottom:0}
            .bar{height:8px;border-radius:5px;background:#e5eaf2;overflow:hidden;width:160px;margin-top:6px}
            .bar i{display:block;height:100%;border-radius:5px}
            .alert{color:#b45309;font-size:13.5px}.stale{color:#b91c1c;font-size:13.5px}
            @media(max-width:760px){.tiles{grid-template-columns:1fr 1fr}.hide{display:none}}
            </style></head><body><div class="wrap">
            """);
        sb.Append($"<h1>Storage across {rows.Count} machine{(rows.Count == 1 ? "" : "s")}</h1>");
        sb.Append($"<div class=\"meta\">From {E(folder)} · made {nowUtc.ToLocalTime().ToString("f", CultureInfo.CurrentCulture)} by Sparewise. Most in need first.");
        if (thresholds?.Describe() is { } levels) sb.Append(" Alert levels: ").Append(E(levels)).Append('.');
        sb.Append("</div>");
        sb.Append("<div class=\"tiles\">");
        sb.Append($"<div class=\"tile\"><b>{rows.Count}</b><span>{(rows.Count == 1 ? "machine" : "machines")} reporting</span></div>");
        sb.Append($"<div class=\"tile{(attention > 0 ? " warn" : "")}\"><b>{attention}</b><span>need attention</span></div>");
        sb.Append($"<div class=\"tile\"><b>{Size(rows.Sum(r => r.CouldFreeBytes))}</b><span>could be freed in total</span></div>");
        sb.Append($"<div class=\"tile{(stale > 0 ? " warn" : "")}\"><b>{stale}</b><span>silent for more than {StatusReports.StaleAfter.TotalDays:0} days</span></div>");
        sb.Append("</div><table><tr><th>Machine</th><th>Drive</th><th>Free</th><th class=\"hide\">Full in</th><th>Could free</th><th class=\"hide\">Reported</th></tr>");
        foreach (var r in rows)
        {
            var used = 1 - r.FreeShare;
            var colour = r.FreeShare < 0.10 ? "#dc2626" : r.FreeShare < 0.20 ? "#d97706" : "#2563eb";
            sb.Append("<tr><td><b>").Append(E(r.Machine)).Append("</b>");
            if (r.Stale) sb.Append($"<div class=\"stale\">No report for {(nowUtc - r.Utc).TotalDays:0} days</div>");
            foreach (var a in r.Alerts) sb.Append("<div class=\"alert\">").Append(E(a)).Append("</div>");
            sb.Append("</td><td>").Append(E(r.Drive)).Append("</td>");
            sb.Append($"<td>{Size(r.FreeBytes)} of {Size(r.TotalBytes)} ({r.FreeShare.ToString("P0", CultureInfo.InvariantCulture)})<div class=\"bar\"><i style=\"width:{(used * 100).ToString("0", CultureInfo.InvariantCulture)}%;background:{colour}\"></i></div></td>");
            sb.Append("<td class=\"hide\">").Append(r.DaysUntilFull is { } d ? $"about {d:0} days" : "not filling").Append("</td>");
            sb.Append("<td>").Append(Size(r.CouldFreeBytes)).Append("</td>");
            sb.Append("<td class=\"hide\">").Append(E(r.Utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))).Append("</td></tr>");
        }
        if (rows.Count == 0) sb.Append("<tr><td colspan=\"6\">No status reports in this folder yet.</td></tr>");
        sb.Append("</table><p class=\"meta\">Each machine writes its own status with <code>sparewise report --to FOLDER --schedule daily</code>. Nothing is sent anywhere else.</p></div></body></html>");
        return sb.ToString();
    }
}
