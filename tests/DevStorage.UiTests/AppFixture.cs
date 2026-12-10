using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

namespace DevStorage.UiTests;

/// <summary>
/// Launches the real published application once and drives it through Windows
/// UI Automation.
///
/// This is the layer the view-model tests cannot reach: a broken {Binding}, a
/// button wired to the wrong command, or a missing AutomationId all pass every
/// headless test and fail here.
///
/// The app is read-only, so exercising it touches nothing on the machine. The
/// projects-scan button is deliberately never clicked, because it opens a modal
/// folder dialog that would hang an unattended run.
/// </summary>
public sealed class AppFixture : IDisposable
{
    public Application Application { get; }
    public UIA3Automation Automation { get; }
    public Window Window { get; }

    /// <summary>A fresh data folder for this run, removed when the fixture is disposed.</summary>
    public string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "ds-ui-" + Guid.NewGuid().ToString("N"));

    public AppFixture()
    {
        Automation = new UIA3Automation();
        // Detailed view, so every control exists; set per process, never saved.
        var start = new System.Diagnostics.ProcessStartInfo(ResolveExecutable()) { UseShellExecute = false };
        start.Environment["DEVSTORAGE_VIEW"] = "detailed";
        start.Environment["DEVSTORAGE_LANG"] = "en";   // tests read English text, whatever the machine's language
        // Its own data folder: settings, history and the remembered app list never touch the owner's.
        start.Environment["DEVSTORAGE_DATA_DIR"] = DataDirectory;
        // Tests drive the window themselves: the first-launch check (which scans by itself) counts as already started.
        Directory.CreateDirectory(DataDirectory);
        File.WriteAllText(Path.Combine(DataDirectory, "first-check-started"), DateTime.UtcNow.ToString("o"));
        // No OneDrive folder: the window must never read the owner's OneDrive in a test.
        foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }) start.Environment[v] = "";
        Application = Application.Launch(start);

        // The window that holds the app's content, chosen each time from all of the
        // process's windows. Under load the process's "main window" can briefly be
        // a hidden helper window of the Fluent library, and waiting on that one
        // never finds anything; the Fluent window can also appear a moment before
        // its content has loaded.
        Window = Retry(
                     () => Application.GetAllTopLevelWindows(Automation)
                         .FirstOrDefault(w => w.FindFirstDescendant(cf => cf.ByAutomationId("SectionNavigation")) is not null),
                     TimeSpan.FromSeconds(90))
                 ?? throw new InvalidOperationException("The main window with its content never appeared.");
    }

    /// <summary>
    /// Walks up from the test binaries to the app's Release output. Keeps the
    /// test independent of where the runner happens to set the working directory.
    /// </summary>
    internal static string ResolveExecutable()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName, "src", "DevStorage.App", "bin", "Release",
                "net10.0-windows", "Sparewise.App.exe");

            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            "Sparewise.App.exe not found. Build the app in Release first.");
    }

    /// <summary>
    /// Buttons that belong to one page appear only on that page, as for a person;
    /// finding one opens its page first.
    /// </summary>
    private static readonly Dictionary<string, string> PageOf = new()
    {
        ["ScanButton"] = "NavOverview", ["DeleteSelectedButton"] = "NavOverview", ["ScanProjectsButton"] = "NavOverview",
        ["FindDuplicatesButton"] = "NavOverview", ["ExportButton"] = "NavOverview", ["TotalFoundText"] = "NavOverview", ["DriveSummaryText"] = "NavOverview",
        ["FindCompressibleButton"] = "NavFreeSpace", ["ShowReportsButton"] = "NavReports"
    };

    public AutomationElement? Find(string automationId, TimeSpan? timeout = null)
    {
        if (PageOf.TryGetValue(automationId, out var page) && !automationId.StartsWith("Nav", StringComparison.Ordinal))
        {
            var nav = Retry(() => Window.FindFirstDescendant(cf => cf.ByAutomationId(page)), TimeSpan.FromSeconds(10));
            if (nav is not null && !nav.Patterns.SelectionItem.Pattern.IsSelected.Value) nav.Patterns.SelectionItem.Pattern.Select();
        }
        return FindHere(automationId, timeout);
    }

    private AutomationElement? FindHere(string automationId, TimeSpan? timeout = null) =>
        Retry(
            () => Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
            timeout ?? TimeSpan.FromSeconds(10));

    /// <summary>
    /// Opens a section of the left navigation (NavOverview, NavFreeSpace, NavReports,
    /// NavSettings). Tests share one window, and pressing Free space now or Reports
    /// moves it to that section, so a test that needs a section opens it itself.
    /// </summary>
    /// <summary>The All items sub-tab of What is using space, where the results list is; an earlier test may have left another tab open.</summary>
    public void ShowAllItems()
    {
        try { ShowSection("AllItemsTab"); } catch (InvalidOperationException) { }
    }

    public void ShowSection(string navAutomationId)
    {
        var item = FindHere(navAutomationId, TimeSpan.FromSeconds(10))
                   ?? throw new InvalidOperationException(navAutomationId + " not found.");
        item.Patterns.SelectionItem.Pattern.Select();
    }

    /// <summary>Polls until the condition holds or the timeout expires.</summary>
    public static T? Retry<T>(Func<T?> probe, TimeSpan timeout) where T : class
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (probe() is { } value) return value;
            }
            catch (Exception)
            {
                // The UI tree is still being built; keep waiting.
            }

            Thread.Sleep(250);
        }

        return null;
    }

    public static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (condition()) return true;
            }
            catch (Exception)
            {
            }

            Thread.Sleep(500);
        }

        return false;
    }

    public void Dispose()
    {
        try
        {
            Application.Close();
            if (!Application.WaitWhileMainHandleIsMissing(TimeSpan.FromSeconds(2)))
                Application.Kill();
        }
        catch (Exception)
        {
            try { Application.Kill(); } catch (Exception) { }
        }

        Application.Dispose();
        Automation.Dispose();
        try { Directory.Delete(DataDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

[CollectionDefinition("App")]
public sealed class AppCollection : ICollectionFixture<AppFixture>;
