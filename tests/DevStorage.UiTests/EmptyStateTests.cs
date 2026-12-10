using FlaUI.Core.AutomationElements;

namespace DevStorage.UiTests;

/// <summary>
/// What the window shows before and during a scan. The screenshot that prompted
/// this was a black rectangle with an empty "Total found" card for seventeen
/// seconds: the app looked broken while it was working.
/// </summary>
public sealed class EmptyStateTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public void Before_scanning_the_window_explains_itself()
    {
        app.ShowSection("NavOverview");
        var text = app.Window
            .FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text))
            .Select(e => e.Name ?? string.Empty)
            .ToArray();

        Assert.Contains(text, t => t.Contains("Where did the space go?", StringComparison.Ordinal));

        // The safety promise belongs where someone decides whether to click.
        Assert.Contains(text, t => t.Contains("Nothing is deleted unless you tick it", StringComparison.Ordinal));
    }

    [Fact]
    public void Before_a_scan_the_page_explains_itself_instead_of_an_empty_total()
    {
        // An empty total reads as a broken app; before the first scan the total is hidden and the empty state
        // explains the page instead (4a76738).
        app.ShowSection("NavOverview");
        var total = app.Find("TotalFoundText", TimeSpan.FromSeconds(2));
        Assert.True(total is null || !string.IsNullOrWhiteSpace(total.Name),
            "A total that shows must never be empty.");
        if (total is null)
            Assert.Contains(app.Window.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Text)),
                e => (e.Name ?? "").Contains("Where did the space go?", StringComparison.Ordinal));
    }

    [Fact]
    public void The_window_opens_on_home_with_smart_scan_and_the_drive()
    {
        app.ShowSection("NavHome");

        Assert.NotNull(app.Find("SmartScanButton", TimeSpan.FromSeconds(5)));
        Assert.False(string.IsNullOrWhiteSpace(app.Find("HomeFreeText")!.Name), "The drive's free space shows before any scan.");
    }
}
