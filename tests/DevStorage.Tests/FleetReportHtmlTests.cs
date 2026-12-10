using DevStorage.Core.Engine;
using Xunit;

namespace DevStorage.Tests;

public sealed class FleetReportHtmlTests
{
    private static readonly DateTime Now = new(2026, 10, 10, 9, 0, 0, DateTimeKind.Utc);
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void Lists_every_machine_with_totals_and_escapes_what_machines_wrote()
    {
        var rows = new List<StatusReports.Row>
        {
            new("LAB-01", Now.AddHours(-2), "C:\\", 256 * GB, 12 * GB, 9, 30 * GB, ["Drive nearly full"], false),
            new("<script>alert(1)</script>", Now.AddDays(-12), "C:\\", 512 * GB, 300 * GB, null, 5 * GB, [], true),
        };

        var html = FleetReportHtml.Render(rows, @"\\server\reports", Now);

        Assert.Contains("Storage across 2 machines", html);
        Assert.Contains("LAB-01", html);
        Assert.Contains("35.0 GB", html);                  // could be freed in total
        Assert.Contains("Drive nearly full", html);
        Assert.Contains("No report for 12 days", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void An_empty_folder_says_so() =>
        Assert.Contains("No status reports in this folder yet", FleetReportHtml.Render([], "C:\\r", Now));
}
