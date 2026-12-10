using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace DevStorage.UiTests;

/// <summary>
/// The three features whose dialogs and clipboard were faked everywhere else,
/// driven through the real window and the real Windows dialogs.
///
/// Opt-in via DEVSTORAGE_REAL_DIALOGS, because it takes focus, uses the real
/// clipboard, and a common file dialog is not something to open unannounced in
/// an ordinary run. Nothing here deletes or modifies anything outside a temp
/// folder it creates.
/// </summary>
public sealed class RealDialogsTest
{
    private static bool OptedIn =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_DIALOGS"));

    private static Window WaitForModal(AppFixture app, Func<Window, bool> match) =>
        AppFixture.Retry(
            () => app.Window.ModalWindows
                      .Concat(app.Application.GetAllTopLevelWindows(app.Automation))
                      .FirstOrDefault(match),
            TimeSpan.FromSeconds(20))
        ?? throw new InvalidOperationException("The dialog never appeared.");

    private static void ScanAndWait(AppFixture app)
    {
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6)));

        app.Find("ScanButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name
                     .Contains("Found", StringComparison.Ordinal) == true,
            TimeSpan.FromMinutes(3)), "The scan never finished.");
    }

    [Fact]
    public void Export_writes_a_report_through_the_real_save_dialog()
    {
        if (!OptedIn) return;

        var folder = Path.Combine(Path.GetTempPath(), "ds-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, "report.md");

        using var app = new AppFixture();
        ScanAndWait(app);

        app.Find("ExportButton")!.AsButton().Invoke();

        var dialog = WaitForModal(app, w => w.Title.Contains("Save", StringComparison.OrdinalIgnoreCase));

        // The standard file-name box in a common save dialog.
        var name = dialog.FindFirstDescendant(cf => cf.ByAutomationId("1001"))!.AsTextBox();
        name.Text = target;
        Keyboard.Press(VirtualKeyShort.ENTER);

        Assert.True(AppFixture.WaitUntil(() => File.Exists(target), TimeSpan.FromSeconds(20)),
            "No report was written.");

        var text = File.ReadAllText(target);
        Assert.Contains("Sparewise Report", text);
        Assert.Contains("Developer and AI artifacts found", text);

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name.Contains("Report saved") == true,
            TimeSpan.FromSeconds(10)), "The window did not confirm the save.");

        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void Copy_path_puts_the_real_path_on_the_real_clipboard()
    {
        if (!OptedIn) return;

        using var app = new AppFixture();
        ScanAndWait(app);

        // Choosing the row shows its details beside the list, with Copy path there.
        app.Find("ResultsList")!.AsListBox().Items.First().Select();
        var copy = AppFixture.Retry(
            () => app.Find("RowDetails")?.FindFirstDescendant(cf => cf.ByName("Copy path")),
            TimeSpan.FromSeconds(10))!;

        copy.AsButton().Invoke();
        Thread.Sleep(500);

        var clipboard = ReadClipboard();

        Assert.False(string.IsNullOrWhiteSpace(clipboard), "Nothing reached the clipboard.");
        Assert.True(Directory.Exists(clipboard!.Trim()),
            $"The clipboard held '{clipboard}', which is not an existing folder.");
    }

    [Fact]
    public void Scan_projects_works_through_the_real_folder_dialog()
    {
        if (!OptedIn) return;

        // A folder with one node_modules in it, created for the test.
        var root = Path.Combine(Path.GetTempPath(), "ds-projects-" + Guid.NewGuid().ToString("N"));
        var package = Path.Combine(root, "app", "node_modules", "left-pad");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "package.json"), """{"name":"left-pad","version":"1.3.0"}""");
        File.WriteAllBytes(Path.Combine(package, "index.js"), new byte[8192]);

        using var app = new AppFixture();

        app.Find("ScanProjectsButton")!.AsButton().Invoke();

        var dialog = WaitForModal(app, w =>
            w.Title.Contains("projects", StringComparison.OrdinalIgnoreCase) ||
            w.Title.Contains("Folder", StringComparison.OrdinalIgnoreCase));

        // The folder dialog's path box; typing a full path and pressing Enter
        // selects it, as a person would.
        var box = dialog.FindFirstDescendant(cf => cf.ByAutomationId("1152"))
                  ?? dialog.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));

        box!.AsTextBox().Text = root;
        Keyboard.Press(VirtualKeyShort.ENTER);
        Thread.Sleep(800);

        // Some builds need a second confirmation on the Select Folder button.
        dialog.FindFirstDescendant(cf => cf.ByName("Select Folder"))?.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ProjectsSummaryText", TimeSpan.FromSeconds(1))?.Name
                     .Contains("1 artifacts", StringComparison.Ordinal) == true,
            TimeSpan.FromMinutes(2)),
            $"The projects panel did not report the node_modules. Status: '{app.Find("StatusText")?.Name}'");

        Directory.Delete(root, recursive: true);
    }

    private static string? ReadClipboard()
    {
        string? text = null;

        // The clipboard needs a single-threaded apartment.
        var thread = new Thread(() =>
        {
            try { text = System.Windows.Clipboard.GetText(); }
            catch (Exception) { text = null; }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        return text;
    }
}
