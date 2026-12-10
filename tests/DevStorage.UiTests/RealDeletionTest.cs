using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace DevStorage.UiTests;

/// <summary>
/// Deletes a real cache through the real window, clicking what a user clicks.
///
/// Opt-in only: it does nothing unless DEVSTORAGE_REAL_DELETE names a location,
/// because it genuinely removes data. It was run once, with permission, against
/// the pnpm store, which pnpm rebuilds on its next install.
/// </summary>
public sealed class RealDeletionTest
{
    [Fact]
    public void Deleting_a_real_cache_through_the_window()
    {
        var target = Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_DELETE");
        if (string.IsNullOrWhiteSpace(target)) return; // not an opted-in run

        var cachePath = Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_DELETE_PATH")!;
        Assert.True(Directory.Exists(cachePath), "The cache to delete is not there to begin with.");

        using var fixture = new AppFixture();
        var app = fixture;

        app.Find("ScanButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name
                     .Contains("Found", StringComparison.Ordinal) == true,
            TimeSpan.FromMinutes(3)), "The scan never finished.");

        // Find the row by its visible name, scrolling as a person would. WPF
        // virtualises list rows, so one below the fold does not exist in the
        // automation tree until it has been scrolled into view.
        var list = app.Find("ResultsList")!;
        AutomationElement? row = null;

        for (var percent = 0; percent <= 100 && row is null; percent += 10)
        {
            if (list.Patterns.Scroll.IsSupported && list.Patterns.Scroll.Pattern.VerticallyScrollable)
            {
                list.Patterns.Scroll.Pattern.SetScrollPercent(-1, percent);
                Thread.Sleep(300);
            }

            row = list.AsListBox().Items
                .FirstOrDefault(i => i.FindFirstDescendant(cf => cf.ByName(target)) is not null);
        }

        Assert.NotNull(row);

        // Choosing the row shows its details beside the list, with the tick box there.
        row!.AsListBoxItem().Select();
        var checkbox = AppFixture.Retry(
            () => app.Find("RowDetails")?.FindFirstDescendant(cf => cf.ByAutomationId("SelectForDeletion")),
            TimeSpan.FromSeconds(10));

        Assert.NotNull(checkbox);
        checkbox!.AsCheckBox().IsChecked = true;

        app.Find("DeleteSelectedButton")!.AsButton().Invoke();

        // The real confirmation dialog, read and then accepted.
        var dialog = AppFixture.Retry(
            // A WPF message box is a modal child of the main window, not a
            // top-level window of its own, so it is looked for in both places.
            () => app.Window.ModalWindows
                      .Concat(app.Application.GetAllTopLevelWindows(app.Automation))
                      .FirstOrDefault(w => w.Title == "Move selected caches to the Recycle Bin"),
            TimeSpan.FromSeconds(15));

        if (dialog is null)
        {
            // Say why, rather than failing on a bare null.
            var windows = app.Application.GetAllTopLevelWindows(app.Automation).Select(w => w.Title);
            var state = checkbox.Patterns.Toggle.IsSupported
                ? checkbox.Patterns.Toggle.Pattern.ToggleState.Value.ToString()
                : "no toggle";

            Assert.Fail(
                $"No confirmation dialog. Checkbox: {state}. " +
                $"Delete button enabled: {app.Find("DeleteSelectedButton")!.IsEnabled}. " +
                $"Status: '{app.Find("StatusText")?.Name}'. Windows: {string.Join(" | ", windows)}");
        }

        var message = string.Join(" ", dialog!
            .FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .Select(t => t.Name));

        File.WriteAllText(
            Path.Combine(Path.GetTempPath(), "devstorage-real-delete-dialog.txt"), message);

        Assert.Contains(target, message);
        Assert.Contains("Recycle Bin", message);

        dialog.FindFirstDescendant(cf => cf.ByName("OK"))!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name
                     .Contains("Found", StringComparison.Ordinal) == true
                  && !Directory.Exists(cachePath),
            TimeSpan.FromMinutes(5)), "The cache was not removed.");
    }
}
