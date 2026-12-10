using FlaUI.Core.AutomationElements;

namespace DevStorage.UiTests;

/// <summary>
/// "Free a set amount" through the real window. It only plans: Clear these caches is never
/// clicked here, and the test checks that planning opened no confirmation and deleted nothing.
/// </summary>
[Collection("App")]
public sealed class FreeTargetTests(AppFixture app)
{
    [Fact]
    public void Asking_for_an_amount_shows_a_plan_and_changes_nothing()
    {
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6)), "The app never became idle.");

        app.ShowSection("NavFreeSpace");
        app.ShowSection("FreeTargetTab");
        var box = app.Find("FreeTargetBox", TimeSpan.FromSeconds(5))!.AsTextBox();
        box.Text = "1";
        app.Find("PlanFreeTargetButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => (app.Find("FreeTargetSummaryText", TimeSpan.FromSeconds(1))?.Name ?? "").Length > 0,
            TimeSpan.FromMinutes(4)), "No plan appeared.");

        var summary = app.Find("FreeTargetSummaryText")!.Name;
        Assert.True(
            summary.StartsWith("To free 1.0 GB:", StringComparison.Ordinal) ||
            summary.StartsWith("This frees", StringComparison.Ordinal) ||
            summary.StartsWith("Nothing here can be freed", StringComparison.Ordinal),
            $"Unexpected plan: {summary}");

        // Planning asks nothing and changes nothing: no confirmation window opened.
        Assert.Empty(app.Window.ModalWindows);
        Assert.Contains("Nothing was changed", app.Find("StatusText")!.Name, StringComparison.Ordinal);

        // An amount that is not a number is refused in words.
        box.Text = "lots";
        app.Find("PlanFreeTargetButton")!.AsButton().Invoke();
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("FreeTargetSummaryText", TimeSpan.FromSeconds(1))?.Name.StartsWith("Enter how much", StringComparison.Ordinal) == true,
            TimeSpan.FromSeconds(10)));

        app.ShowSection("NavOverview");
    }
}
