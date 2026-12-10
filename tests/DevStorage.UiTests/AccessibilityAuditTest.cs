using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace DevStorage.UiTests;

/// <summary>
/// What a screen reader hears on every page: each control a person can use must have a
/// real name, never empty and never an internal type name (a list item without a name
/// is read as "DevStorage.App.ViewModels.SomethingRowViewModel").
/// </summary>
[Collection("App")]
public sealed class AccessibilityAuditTest(AppFixture app)
{
    private static readonly ControlType[] Interactive =
        [ControlType.Button, ControlType.CheckBox, ControlType.ComboBox, ControlType.Edit, ControlType.ListItem, ControlType.RadioButton, ControlType.Slider, ControlType.Hyperlink];

    [Fact]
    public void Every_control_on_every_page_has_a_name_a_screen_reader_can_say()
    {
        var problems = new List<string>();
        // Lists fill only after a scan: run one so their rows are checked too.
        app.ShowSection("NavHome");
        HomeOverview();
        var smart = app.Find("SmartScanButton")!.AsButton();
        AppFixture.WaitUntil(() => smart.IsEnabled, TimeSpan.FromMinutes(3));   // another test may still be scanning
        smart.Invoke();
        AppFixture.WaitUntil(() => app.Find("RecommendationList", TimeSpan.FromSeconds(1))?.FindAllChildren().Length > 0, TimeSpan.FromMinutes(3));

        foreach (var page in new[] { "NavHome", "NavOverview", "NavDriveMap", "NavApps", "NavSystem", "NavFreeSpace", "NavReports", "NavSettings" })
        {
            app.ShowSection(page);
            Thread.Sleep(1500);
            foreach (var e in app.Window.FindAllDescendants().Where(e => Interactive.Contains(e.ControlType) && e.IsOffscreen == false))
            {
                string name;
                try { name = e.Name ?? ""; } catch { continue; }
                // Scrollbar parts: screen readers skip them by design.
                if (e.AutomationId is "PageUp" or "PageDown" or "LineUp" or "LineDown" or "PageLeft" or "PageRight" or "LineLeft" or "LineRight"
                    or "PART_LineUpButton" or "PART_LineDownButton") continue;   // the Fluent library's own scroll bar arrows
                if (string.IsNullOrWhiteSpace(name))
                    problems.Add($"{page}: unnamed {e.ControlType} (id '{e.AutomationId}')");
                else if (name.StartsWith("DevStorage.", StringComparison.Ordinal) || name.Contains("ViewModel", StringComparison.Ordinal))
                    problems.Add($"{page}: {e.ControlType} read as '{name}'");
            }
        }

        File.WriteAllText(Path.Combine(Path.GetTempPath(), "ds-a11y.txt"), string.Join("\n", problems.Distinct()));
        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(40)));
    }

    [Fact]
    public void Tab_reaches_every_main_control_on_Home_without_getting_stuck()
    {
        app.ShowSection("NavHome");
        HomeOverview();
        app.Window.Focus();
        // Another window (Windows' touch keyboard host, a VM) can hold the keyboard: bring the app to the front first.
        app.Window.SetForeground();
        Thread.Sleep(300);
        app.Find("AskBox")!.Click();   // a real click takes the keyboard back from any other window
        Thread.Sleep(200);
        var seen = new List<string>();
        for (var i = 0; i < 80; i++)
        {
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.TAB);
            Thread.Sleep(80);
            var focused = app.Automation.FocusedElement();
            // Some elements (a text run, another window) do not support AutomationId: read it without throwing.
            var autoId = focused.Properties.AutomationId.ValueOrDefault;
            seen.Add(autoId is { Length: > 0 } id ? id : $"{focused.Properties.Name.ValueOrDefault}[{focused.Properties.ControlType.ValueOrDefault}/{focused.Properties.FrameworkId.ValueOrDefault}]");
        }

        foreach (var id in new[] { "AskButton", "SmartScanButton" })
            Assert.Contains(id, seen);
        // The Can it come back? card on Overview offers Check my drive until the check has run, then Open.
        Assert.Contains(seen, s => s is "CheckComebackSummaryButton" or "OpenComebackButton");
        Assert.Contains(seen, s => s.StartsWith("Nav", StringComparison.Ordinal) || s == "SectionNavigation");
        Assert.True(seen.Distinct().Count() > 5, "Focus did not move: " + string.Join(", ", seen.Distinct()));
    }

    /// <summary>Home's Overview tab, where Smart Scan is: another test sharing the window may have left another tab open.</summary>
    private void HomeOverview()
    {
        app.Find("HomeOverviewTab")?.Patterns.SelectionItem.PatternOrDefault?.Select();
        Thread.Sleep(500);
    }
}
