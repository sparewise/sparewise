using FlaUI.Core.AutomationElements;

namespace DevStorage.UiTests;

/// <summary>
/// End-to-end through the real window: launch, click Scan, wait, read results.
/// Everything the app does here is read-only.
/// </summary>
[Collection("App")]
public sealed class ScanFlowTests(AppFixture app)
{
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(3);

    [Fact]
    public void The_window_title_names_the_app_and_its_version()
    {
        // The version has to be visible somewhere: a bug report that does not
        // say which build it came from is a guess.
        // A build made from source (version 0.1.0) says so instead: "Sparewise (test build)".
        Assert.StartsWith("Sparewise", app.Window.Title);
        Assert.Matches(@"\d+\.\d+\.\d+|\(test build\)", app.Window.Title);
    }

    [Fact]
    public void Drive_capacity_is_shown_before_any_scan()
    {
        // Context should be there on arrival, not only after scanning.
        var drive = app.Find("DriveSummaryText");

        Assert.NotNull(drive);
        Assert.Contains("free of", drive!.Name);
    }

    [Fact]
    public void The_scan_button_is_present_and_enabled()
    {
        // An earlier test may still be scanning, which disables the button by
        // design. Wait for idle rather than asserting into a race.
        var enabled = AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6));

        Assert.True(enabled, "The Scan button never became enabled.");
    }

    [Fact]
    public void Clicking_scan_produces_results_and_a_total()
    {
        var scan = app.Find("ScanButton")!.AsButton();
        scan.Invoke();

        // The status line is the app's own statement that it finished.
        var finished = AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(2))?.Name
                     .Contains("Found", StringComparison.Ordinal) == true,
            ScanTimeout);

        Assert.True(finished, "The scan did not report completion in time.");

        var status = app.Find("StatusText")!.Name;
        Assert.Contains("Nothing was modified", status);

        var total = app.Find("TotalFoundText")!.Name;
        Assert.False(string.IsNullOrWhiteSpace(total), "No total was displayed.");
        Assert.Matches(@"^\d+(\.\d+)?\s(B|KB|MB|GB|TB)$", total);

        var list = app.Find("ResultsList")!.AsListBox();
        Assert.NotEmpty(list.Items);
    }

    [Fact]
    public void A_result_row_offers_a_path_and_a_cleanup_command_but_no_delete()
    {
        var scan = app.Find("ScanButton")!.AsButton();
        scan.Invoke();

        // Wait for the scan to finish, not just for rows: rows from an earlier scan are cleared
        // and refilled while it runs, and a row read too early disappears under the test.
        AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.IsEnabled == true &&
                  app.Find("ResultsList", TimeSpan.FromSeconds(2))?.AsListBox().Items.Length > 0,
            ScanTimeout);

        app.ShowAllItems();
        var list = app.Find("ResultsList")!.AsListBox();
        var first = list.Items.First();

        // Choosing a row shows its details beside the list (redesign); its buttons are there.
        first.Select();
        var buttons = AppFixture.Retry(
            () =>
            {
                var found = app.Find("RowDetails", TimeSpan.FromSeconds(1))?
                    .FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))
                    .Select(b => b.Name)
                    .ToArray() ?? [];
                return found.Any(n => n.Contains("Copy path", StringComparison.Ordinal)) ? found : null;
            },
            TimeSpan.FromSeconds(10));

        Assert.NotNull(buttons);
        Assert.Contains(buttons!, n => n.Contains("Copy path", StringComparison.Ordinal));

        // The safety guarantee, asserted through the real UI: no delete control
        // exists anywhere in a result row.
        Assert.DoesNotContain(buttons!, n =>
            n.Contains("Delete", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("Remove", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("Clean now", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Results_appear_while_the_scan_is_still_running()
    {
        // A scan from an earlier test disables the button; clicking a disabled
        // button throws rather than failing an assertion.
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6)), "The Scan button never became enabled.");

        // Found before the click and then read cheaply: once caches are cleared a scan takes
        // seconds, and searching the whole window during it would miss the moment rows and
        // "Scanning" are both on screen.
        var list = app.Find("ResultsList", TimeSpan.FromSeconds(10))!;
        var statusText = app.Find("StatusText", TimeSpan.FromSeconds(10))!;
        var scan = app.Find("ScanButton")!.AsButton();

        // The point of streaming: rows land before the scan finishes.
        scan.Invoke();

        var populatedEarly = AppFixture.WaitUntil(
            () =>
            {
                var status = statusText.Name ?? string.Empty;
                var rows = list.FindAllChildren().Length;

                // Rows present while the status still says "Scanning".
                return rows > 0 && status.Contains("Scanning", StringComparison.Ordinal);
            },
            TimeSpan.FromMinutes(2));

        Assert.True(populatedEarly,
            "No results appeared before the scan finished; the window stays blank while it works.");
    }
    [Fact]
    public void Deletion_requires_an_explicit_selection()
    {
        // This test used to assert that no delete control existed anywhere.
        // That guarantee was deliberately replaced: deletion is offered, but
        // only for caches that rebuild by themselves, and only on something the
        // user ticked. The guarantee now worth asserting is that the button
        // exists and that nothing arrives pre-selected.
        var delete = app.Find("DeleteSelectedButton", TimeSpan.FromSeconds(5));
        Assert.NotNull(delete);

        var ticked = app.Window
            .FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.CheckBox))
            .Where(c => c.Patterns.Toggle.IsSupported)
            .Count(c => c.Patterns.Toggle.Pattern.ToggleState.Value == FlaUI.Core.Definitions.ToggleState.On);

        Assert.Equal(0, ticked);
    }

    [Fact]
    public void No_control_offers_to_delete_everything_at_once()
    {
        // "Clean all" is the affordance that turns a careful tool into the kind
        // people regret installing.
        var everyButton = app.Window
            .FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button))
            .Select(b => b.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain(everyButton, n =>
            n.Contains("Clean all", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("Delete all", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("Erase", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Free_space_now_proposes_compression_without_changing_anything()
    {
        // Read-only: it samples folders (without touching their access times)
        // and shows a proposal. Compress is never clicked here.
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6)));
        app.Find("ScanButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name.Contains("Found", StringComparison.Ordinal) == true,
            TimeSpan.FromMinutes(3)), "The scan never finished.");

        app.Find("FindCompressibleButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => (app.Find("CompressSummaryText", TimeSpan.FromSeconds(1))?.Name ?? "").Length > 0,
            TimeSpan.FromMinutes(3)), "No compression proposal appeared.");

        var summary = app.Find("CompressSummaryText")!.Name;
        Assert.True(summary.Contains("Nothing is deleted") || summary.Contains("No folder is"),
            $"Unexpected summary: {summary}");
    }

    [Fact]
    public void Update_and_report_buttons_are_present_and_a_zip_copy_says_updates_need_the_installer()
    {
        // Both sit in the Help and feedback menu (redesign): open it, then find them in the menu that pops up.
        app.Find("HelpMenuButton")!.AsButton().Invoke();
        FlaUI.Core.AutomationElements.AutomationElement? InMenu(string id) => AppFixture.Retry(
            () => app.Automation.GetDesktop().FindFirstDescendant(cf => cf.ByAutomationId(id)), TimeSpan.FromSeconds(5));
        Assert.NotNull(InMenu("ReportProblemButton"));
        var check = InMenu("CheckForUpdatesButton");
        Assert.NotNull(check);

        // The test build is not installed by Velopack, so it must say so and
        // go no further (no download, no restart). Report a problem is not
        // clicked: it opens a browser.
        Assert.True(AppFixture.WaitUntil(() => check!.AsButton().IsEnabled, TimeSpan.FromMinutes(3)));
        check!.AsMenuItem().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name.Contains("installed version") == true,
            TimeSpan.FromSeconds(20)), $"Unexpected status: {app.Find("StatusText")?.Name}");
    }
}
