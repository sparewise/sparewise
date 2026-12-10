using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>With updates managed by the organization, the fleet summary shows who still runs an older Sparewise.</summary>
public sealed class FleetVersionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("fleet-ver-").FullName;
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private void Report(string machine, string? version)
    {
        var ver = version is null ? "" : $"\"version\":\"{version}\",";
        File.WriteAllText(Path.Combine(_folder, machine + ".json"),
            $"{{\"schema\":\"devstorage.status/1\",\"machine\":\"{machine}\",{ver}\"utc\":\"{Now.AddHours(-1):O}\"," +
            "\"drive\":{\"name\":\"C:\\\\\",\"totalBytes\":1000000000000,\"freeBytes\":500000000000},\"alerts\":[]}");
    }

    [Theory]
    [InlineData("0.3.43.0", "0.3.43")]
    [InlineData("0.3.43", "0.3.43")]
    [InlineData("0.3.43-test.1+abc", "0.3.43")]
    [InlineData("garbage", null)]
    [InlineData(null, null)]
    public void Versions_are_read_the_way_releases_are_numbered(string? text, string? expected) =>
        Assert.Equal(expected, StatusReports.ParseVersion(text)?.ToString());

    [Fact]
    public void A_machine_behind_the_newest_in_the_folder_is_flagged_and_listed_first()
    {
        Report("LAPTOP-NEW", "0.3.43.0");
        Report("LAPTOP-OLD", "0.3.41.0");
        Report("LAPTOP-OLDREPORT", null);   // a report from before versions were read: no alert, no guess

        var rows = StatusReports.Read(_folder, Now, StatusReports.Thresholds.None);

        var old = rows.Single(r => r.Machine == "LAPTOP-OLD");
        Assert.Contains(old.Alerts, a => a.Contains("0.3.41") && a.Contains("0.3.43"));
        Assert.Equal("LAPTOP-OLD", rows[0].Machine);
        Assert.Empty(rows.Single(r => r.Machine == "LAPTOP-NEW").Alerts);
        Assert.Empty(rows.Single(r => r.Machine == "LAPTOP-OLDREPORT").Alerts);
        Assert.Contains("0.3.41", FleetReportCsv.Render(rows));
    }

    [Fact]
    public void All_on_the_same_version_raises_nothing()
    {
        Report("A", "0.3.43.0");
        Report("B", "0.3.43.0");
        Assert.All(StatusReports.Read(_folder, Now, StatusReports.Thresholds.None), r => Assert.Empty(r.Alerts));
    }
}
