using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Crash timeline and battery wear (PC health, 2026-10-17): grouping and parsing, on made-up data.</summary>
public class PcHealthTests
{
    [Fact]
    public void Crashes_of_one_program_are_one_line_and_blue_screens_come_first()
    {
        var t = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var groups = StabilityTimeline.Summarize(
        [
            new(t, StabilityKind.AppCrash, "chrome.exe"),
            new(t.AddDays(2), StabilityKind.AppCrash, "Chrome.exe"),
            new(t.AddDays(1), StabilityKind.SystemCrash, "Windows"),
            new(t.AddDays(3), StabilityKind.AppHang, "notepad.exe"),
        ]);

        Assert.Equal(StabilityKind.SystemCrash, groups[0].Kind);
        var chrome = Assert.Single(groups, g => g.Kind == StabilityKind.AppCrash);
        Assert.Equal(2, chrome.Count);
        Assert.Equal(t, chrome.FirstUtc);
        Assert.Equal(t.AddDays(2), chrome.LastUtc);
    }

    [Theory]
    [InlineData("9PLM9XGG6VKS-OpenAI.Codex", "OpenAI.Codex (Store app)")]
    [InlineData("2026-10 Cumulative Update for Windows 11 (KB5050001)", "2026-10 Cumulative Update for Windows 11 (KB5050001)")]
    [InlineData(null, "A Windows update")]
    public void Update_titles_read_plainly(string? raw, string expected) =>
        Assert.Equal(expected, StabilityTimeline.UpdateTitle(raw));

    [Fact]
    public void A_battery_report_gives_wear_and_cycles()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
              <Batteries>
                <Battery>
                  <Id>5B10W51874</Id><Manufacturer>LGC</Manufacturer>
                  <DesignCapacity>57000</DesignCapacity><FullChargeCapacity>45600</FullChargeCapacity><CycleCount>312</CycleCount>
                </Battery>
              </Batteries>
            </BatteryReport>
            """;

        var b = Assert.Single(BatteryHealth.Parse(xml));
        Assert.Equal("LGC 5B10W51874", b.Name);
        Assert.Equal(80, b.HealthPercent);
        Assert.Equal(312, b.CycleCount);
    }

    [Fact]
    public void A_desktop_report_lists_no_battery()
    {
        Assert.Empty(BatteryHealth.Parse("""<BatteryReport xmlns="http://schemas.microsoft.com/battery/2012"><Batteries/></BatteryReport>"""));
    }
}
