using FlaUI.Core.AutomationElements;

namespace DevStorage.UiTests;

/// <summary>
/// Asserts that every control the view model drives actually exists in the
/// window.
///
/// This class exists because a panel was once described as shipped while its
/// XAML had silently failed to apply. The build passed, because missing markup
/// is not a compile error, and the view-model tests passed, because they never
/// look at the window. A feature bound to nothing looks exactly like a feature
/// that works, from every direction except this one.
/// </summary>
[Collection("App")]
public sealed class PanelsPresentTests(AppFixture app)
{
    [Theory]
    [InlineData("ScanButton")]
    [InlineData("ScanProjectsButton")]
    [InlineData("FindDuplicatesButton")]
    [InlineData("ExportButton")]
    [InlineData("TotalFoundText")]
    [InlineData("DriveSummaryText")]
    [InlineData("StatusText")]
    [InlineData("ResultsList")]
    [InlineData("UsageCaveatText")]
    public void The_control_exists_in_the_window(string automationId)
    {
        app.ShowSection("NavOverview");
        Assert.NotNull(app.Find(automationId, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void The_window_qualifies_what_used_means()
    {
        // Every row makes a usage claim, so the qualification has to be beside
        // them. It was set in the view model and displayed nowhere, which meant
        // the app asserted "used 5 months ago" with the caveat stripped off.
        var caveat = app.Find("UsageCaveatText", TimeSpan.FromSeconds(5));

        Assert.NotNull(caveat);
        Assert.False(string.IsNullOrWhiteSpace(caveat!.Name), "The caveat is present but empty.");
        Assert.Contains("access times", caveat.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_results_panel_is_reachable_once_its_command_has_run()
    {
        // Collapsed panels are not in the automation tree, so the check is that
        // each one appears after the thing that fills it. A panel that never
        // appears is a binding that goes nowhere.
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6)), "The Scan button never became enabled.");

        app.Find("ScanButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name
                     .Contains("Found", StringComparison.Ordinal) == true,
            TimeSpan.FromMinutes(3)), "The scan did not finish.");

        // Scanning fills the change panel, which proves it is bound and rendered (its own sub-tab since the redesign).
        app.ShowSection("ChangesTab");
        Assert.NotNull(app.Find("ChangeSummaryText", TimeSpan.FromSeconds(10)));

        // And the virtual disk panel, which on a machine with Docker or WSL
        // reports the largest single item the tool finds.
        app.ShowSection("ExtrasTab");
        Assert.NotNull(app.Find("VirtualDisksHeading", TimeSpan.FromSeconds(10)));

        // The plan is the answer someone arrived for, so it has to be there and
        // has to say something rather than appearing empty.
        app.ShowSection("WorthDoingTab");
        Assert.NotNull(app.Find("ActionsHeading", TimeSpan.FromSeconds(10)));

        var summary = app.Find("ActionsSummaryText", TimeSpan.FromSeconds(10));
        Assert.NotNull(summary);
        Assert.False(string.IsNullOrWhiteSpace(summary!.Name), "The plan summary is empty.");

        app.Find("FindDuplicatesButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => { try { app.ShowSection("ExtrasTab"); } catch (InvalidOperationException) { } return app.Find("DuplicatesSummaryText", TimeSpan.FromSeconds(2)) is not null; },
            TimeSpan.FromMinutes(3)), "The duplicates panel never appeared.");
    }
}
