using FlaUI.Core;
using FlaUI.UIA3;

namespace DevStorage.UiTests;

/// <summary>The window as a new user sees it: the simple view, without developer tools.</summary>
public sealed class SimpleViewTests
{
    [Fact]
    public void The_simple_view_hides_developer_tools_and_offers_the_switch()
    {
        // Its own data folder, so no saved preference applies and nothing of the
        // owner's is read or written.
        var data = Path.Combine(Path.GetTempPath(), "ds-simple-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);

        var start = new System.Diagnostics.ProcessStartInfo(AppFixture.ResolveExecutable()) { UseShellExecute = false };
        start.Environment["DEVSTORAGE_DATA_DIR"] = data;
        Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "first-check-started"), "");   // no first-launch scan in tests
        using var automation = new UIA3Automation();
        using var app = Application.Launch(start);

        try
        {
            var window = AppFixture.Retry(
                () => app.GetAllTopLevelWindows(automation)
                    .FirstOrDefault(w => w.FindFirstDescendant(cf => cf.ByAutomationId("SectionNavigation")) is not null),
                TimeSpan.FromSeconds(90))!;

            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("DetailedViewToggle")));
            Assert.NotNull(window.FindFirstDescendant(cf => cf.ByAutomationId("NavFreeSpace")));
            Assert.Null(window.FindFirstDescendant(cf => cf.ByAutomationId("ScanProjectsButton")));
            Assert.Null(window.FindFirstDescendant(cf => cf.ByAutomationId("ExportButton")));
        }
        finally
        {
            app.Close();
            Thread.Sleep(500);
            try { Directory.Delete(data, recursive: true); } catch (IOException) { }
        }
    }
}
