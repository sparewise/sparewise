using System.Globalization;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>The fleet summary for Excel and Power BI, and the alert levels an organization sets for it.</summary>
public sealed class FleetReportCsvTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 9, 0, 0, DateTimeKind.Utc);
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void One_row_per_machine_with_fixed_columns_invariant_numbers_and_quoted_text()
    {
        var rows = new List<StatusReports.Row>
        {
            new("LAB-01", Now.AddHours(-2), "C:\\", 256 * GB, 12 * GB, 9, 30 * GB, ["Drive nearly full", "Say \"hi\""], false),
            new("=HYPERLINK(\"x\")", Now.AddDays(-12), "D:\\", 512 * GB, 300 * GB, null, 5 * GB, [], true),
        };

        var csv = FleetReportCsv.Render(rows);
        var lines = csv.TrimStart('\uFEFF').Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("\uFEFF", csv);   // Excel reads it as UTF-8
        Assert.Equal(string.Join(",", FleetReportCsv.Columns), lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Equal("\"LAB-01\",2026-10-12T07:00:00Z,false,\"C:\\\"," + (256 * GB) + "," + (12 * GB) + ",0.0469,0.9531,9," + (30 * GB) + ",2,\"Drive nearly full | Say \"\"hi\"\"\",true,", lines[1]);   // empty Version: this report has none
        Assert.StartsWith("\"'=HYPERLINK(\"\"x\"\")\"", lines[2]);   // never a formula in a spreadsheet
        Assert.Contains(",true,\"D:\\\",", lines[2]);                // stale
        Assert.Contains(",,", lines[2]);                            // no days until full: empty cell
        Assert.EndsWith(",0,\"\",true,", lines[2]);                  // silent machines need attention
        Assert.DoesNotContain(1.ToString("0.0", CultureInfo.CurrentCulture) == "1,0" ? "0,0469" : "never", csv);
    }

    [Fact]
    public void Alert_levels_flag_machines_below_the_free_space_or_days_until_full_and_say_which()
    {
        var levels = new StatusReports.Thresholds(20 * GB, 30);

        Assert.Empty(levels.AlertsFor(50 * GB, 90));
        Assert.Equal(["Free space 10 GB is below the 20 GB alert level."], levels.AlertsFor(10 * GB, null));
        Assert.Equal(["May be full in about 12 days (alert level 30)."], levels.AlertsFor(50 * GB, 12.4));
        Assert.Equal(2, levels.AlertsFor(10 * GB, 12).Count());
        Assert.Equal("free space under 20 GB, full within 30 days", levels.Describe());
        Assert.Null(StatusReports.Thresholds.None.Describe());
        Assert.Empty(StatusReports.Thresholds.None.AlertsFor(1, 1));
    }

    [Fact]
    public void Alert_levels_come_from_the_organization_policy_and_zero_means_off()
    {
        var policy = new ManagedPolicy { FleetAlertFreeBelowBytes = 25 * GB, FleetAlertDaysUntilFullBelow = 0 };
        var levels = StatusReports.Thresholds.FromPolicy(policy);
        Assert.Equal(25 * GB, levels.FreeBelowBytes);
        Assert.Null(levels.DaysUntilFullBelow);
        Assert.Equal(StatusReports.Thresholds.None, StatusReports.Thresholds.FromPolicy(ManagedPolicy.None));
    }

    [Fact]
    public void Reading_a_folder_adds_the_level_alerts_to_the_machines_own_and_sorts_them_first()
    {
        using var box = new SandboxDirectory();
        string Report(string machine, long free, long total, string days = "") => $$"""
            {"schema":"devstorage.status/1","machine":"{{machine}}","utc":"{{Now:O}}",
             "drive":{"name":"C:\\","totalBytes":{{total}},"freeBytes":{{free}}}{{days}},
             "alerts":["Own alert"]}
            """;
        File.WriteAllText(Path.Combine(box.Root, "a.json"), Report("ROOMY", 400 * GB, 500 * GB));
        File.WriteAllText(Path.Combine(box.Root, "b.json"), Report("TIGHT", 15 * GB, 500 * GB, ",\"daysUntilFull\":10"));

        var rows = StatusReports.Read(box.Root, Now, new StatusReports.Thresholds(20 * GB, 30));

        var tight = rows.Single(r => r.Machine == "TIGHT");
        Assert.Equal(["Own alert", "Free space 15 GB is below the 20 GB alert level.", "May be full in about 10 days (alert level 30)."], tight.Alerts);
        Assert.Equal(["Own alert"], rows.Single(r => r.Machine == "ROOMY").Alerts);
        Assert.Equal("TIGHT", rows[0].Machine);

        var html = FleetReportHtml.Render(rows, box.Root, Now, new StatusReports.Thresholds(20 * GB, 30));
        Assert.Contains("Alert levels: free space under 20 GB, full within 30 days.", html);
        Assert.Contains("below the 20 GB alert level", html);
    }
}
