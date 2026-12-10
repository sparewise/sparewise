using DevStorage.Core.Engine;
using Xunit;

namespace DevStorage.Tests;

public sealed class StatusReportsTests
{
    private static readonly DateTime Now = new(2026, 10, 3, 12, 0, 0, DateTimeKind.Utc);

    private static string Report(string machine, DateTime utc, long free, long total = 1000, string alerts = "") => $$"""
        {"schema":"devstorage.status/1","machine":"{{machine}}","utc":"{{utc:O}}",
         "drive":{"name":"C:\\","totalBytes":{{total}},"freeBytes":{{free}}},
         "couldFree":{"cachesThatRebuildBytes":10,"windowsJunkBytes":5,"npmToolsBytes":1},
         "alerts":[{{alerts}}]}
        """;

    [Fact]
    public void Machines_most_in_need_come_first_and_silent_ones_are_flagged()
    {
        using var box = new SandboxDirectory();
        File.WriteAllText(Path.Combine(box.Root, "roomy.json"), Report("ROOMY", Now, 800));
        File.WriteAllText(Path.Combine(box.Root, "tight.json"), Report("TIGHT", Now, 50));
        File.WriteAllText(Path.Combine(box.Root, "alert.json"), Report("ALERT", Now, 900, alerts: "\"Free space is below the floor.\""));
        File.WriteAllText(Path.Combine(box.Root, "silent.json"), Report("SILENT", Now.AddDays(-9), 700));
        File.WriteAllText(Path.Combine(box.Root, "other.json"), """{"schema":"something/1"}""");
        File.WriteAllText(Path.Combine(box.Root, "broken.json"), "{ not json");

        var rows = StatusReports.Read(box.Root, Now);

        Assert.Equal(["SILENT", "ALERT", "TIGHT", "ROOMY"], rows.Select(r => r.Machine));
        Assert.True(rows[0].Stale);
        Assert.False(rows[2].Stale);
        Assert.Equal(16, rows[2].CouldFreeBytes);
        Assert.Equal(0.05, rows[2].FreeShare, 3);
    }

    [Fact]
    public void A_machine_name_becomes_a_safe_file_name()
    {
        Assert.Equal("LAB-PC_2.json", StatusReports.FileName("LAB-PC_2"));
        Assert.Equal("ab.json", StatusReports.FileName(@"..\a/b"));
        Assert.Equal("machine.json", StatusReports.FileName(@"\/:"));
    }
}
