using FlaUI.Core.AutomationElements;

namespace DevStorage.UiTests;

/// <summary>
/// Every feature a person reaches from the window, used for real and checked
/// against what is known to be on disk: generated files under C:\DevStorageTest
/// (tools/make-testdata.ps1), plus read-only sections that list the machine.
///
/// Opt-in via DEVSTORAGE_WALKTHROUGH, because it maps the whole system drive
/// (folder listings only) and needs the generated folder. It never clicks
/// anything that changes the machine: no uninstall, no delete, no shrink, no
/// start-at-sign-in, no Gradle limit. Problems are collected and reported
/// together, so one broken feature does not hide the next.
/// </summary>
public sealed class FeatureWalkthroughTest
{
    private const string TestRoot = @"C:\DevStorageTest";

    private static bool OptedIn =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEVSTORAGE_WALKTHROUGH"));

    private readonly List<string> _problems = [];
    private readonly List<string> _seen = [];

    private void Check(bool ok, string problem) { if (!ok) _problems.Add(problem); }

    private static string Text(AppFixture app, string id) => app.Find(id, TimeSpan.FromSeconds(3))?.Name ?? "<missing>";

    private static int Rows(AppFixture app, string id) =>
        app.Find(id, TimeSpan.FromSeconds(3))?.FindAllChildren().Length ?? -1;

    private static bool WaitText(AppFixture app, string id, Func<string, bool> done, TimeSpan timeout) =>
        AppFixture.WaitUntil(() => done(Text(app, id)), timeout);

    private void Click(AppFixture app, string id)
    {
        var button = (app.Find(id, TimeSpan.FromSeconds(10)) ?? throw new InvalidOperationException(id + " not found")).AsButton();
        if (!AppFixture.WaitUntil(() => button.IsEnabled, TimeSpan.FromMinutes(1)))
        {
            _problems.Add($"{id} stayed disabled for a minute. Status: {Text(app, "StatusText")}");
            return;
        }
        button.Invoke();
    }

    [Fact]
    public void Every_feature_gives_the_right_result_in_the_real_window()
    {
        if (!OptedIn) return;
        Assert.True(Directory.Exists(TestRoot), "Run tools/make-testdata.ps1 first.");

        using var app = new AppFixture();

        foreach (var (name, step) in new (string, Action<AppFixture>)[]
                 { ("Smart Scan", SmartScan), ("Drive map", DriveMap), ("Can it come back", Comeback), ("Ask", Ask), ("Apps", Apps), ("Windows extras", WindowsExtras),
                   ("Free space", FreeSpace), ("Reports", Reports), ("Settings", Settings) })
        {
            try { step(app); }
            catch (Exception ex) { _problems.Add($"{name}: stopped with {ex.GetType().Name}: {ex.Message}"); }
        }

        var report = "Seen:\n  " + string.Join("\n  ", _seen) + "\nProblems:\n  " + string.Join("\n  ", _problems);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "ds-walkthrough.txt"), report);
        Assert.True(_problems.Count == 0, report);
    }

    private void SmartScan(AppFixture app)
    {
        app.ShowSection("NavHome");
        Check(Text(app, "HomeFreeText").EndsWith("GB", StringComparison.Ordinal), "Home: free space missing: " + Text(app, "HomeFreeText"));
        Click(app, "SmartScanButton");
        var finished = AppFixture.WaitUntil(() => Rows(app, "RecommendationList") > 0 || Text(app, "StatusText").Contains("Nothing was changed"), TimeSpan.FromMinutes(3));
        Check(finished, "Smart Scan: never finished. Step: " + Text(app, "SmartScanStepText") + " Status: " + Text(app, "StatusText"));
        _seen.Add($"Smart Scan: {Rows(app, "RecommendationList")} recommendations; status '{Text(app, "StatusText")}'");

        // What is using space was filled by Smart Scan.
        app.ShowSection("NavOverview");
        Check(Rows(app, "ResultsList") > 0, "Smart Scan: What is using space has no rows afterwards");
        _seen.Add($"What is using space: {Rows(app, "ResultsList")} rows, total '{Text(app, "TotalFoundText")}', hero '{Text(app, "HeroHeadlineText")}'");
    }

    private void DriveMap(AppFixture app)
    {
        app.ShowSection("NavDriveMap");
        var combo = app.Find("MapDriveCombo")!.AsComboBox();
        _seen.Add("Drive map choices: " + string.Join(", ", combo.Items.Select(i => i.Name)));
        Click(app, "MapDriveButton");
        // The map fills in while it is counted: tiles appear before mapping has finished.
        var liveTiles = AppFixture.WaitUntil(() =>
            Text(app, "DriveMapStatusText").Contains("so far") &&
            (app.Find("DriveMapTiles", TimeSpan.FromSeconds(1))?.FindAllChildren().Length ?? 0) > 0, TimeSpan.FromMinutes(2));
        _seen.Add("Drive map while counting: " + (liveTiles ? "tiles shown before it finished" : "no tiles until the end"));
        Check(liveTiles, "Drive map: no tiles appeared while mapping");
        var mapped = WaitText(app, "DriveMapStatusText", t => t.Contains("mapped in"), TimeSpan.FromMinutes(5));
        Check(mapped, "Drive map: never finished: " + Text(app, "DriveMapStatusText"));
        _seen.Add("Drive map: " + Text(app, "DriveMapStatusText"));
        if (!mapped) return;

        // What is this folder? C:\Windows is explained and marked as Windows' own.
        if (OpenRow(app, "Windows"))
        {
            var verdict = Text(app, "FolderVerdictText");
            _seen.Add("About C:\\Windows: " + verdict + " | " + Text(app, "FolderAboutText"));
            Check(verdict == "Leave to Windows", "What is this folder: C:\\Windows shows '" + verdict + "'");
            Click(app, "MapUpButton");
            Thread.Sleep(1000);
        }
        else _problems.Add("Drive map: Windows is not in the folder list of C:\\");

        // Open C:\DevStorageTest from the folder list, as a person would.
        if (!OpenRow(app, "DevStorageTest")) { _problems.Add("Drive map: DevStorageTest is not in the folder list of C:\\"); return; }
        var status = Text(app, "DriveMapStatusText");
        _seen.Add("Opened DevStorageTest: " + status + " | rows: " + string.Join(", ", RowNames(app, "DriveRowsList")));
        Check(RowNames(app, "DriveRowsList").Any(n => n.Contains("Largest")), "Drive map: Largest folder not listed inside DevStorageTest");

        // Duplicates: 3 sets, 11 MB.
        Click(app, "FindDuplicatesHereButton");
        var dup = WaitText(app, "DuplicatesHereStatusText", t => t.Contains("Nothing was changed") || t.StartsWith("Could not"), TimeSpan.FromMinutes(2));
        var dupText = Text(app, "DuplicatesHereStatusText");
        _seen.Add("Duplicates: " + dupText + " | rows " + Rows(app, "DuplicateRowsList"));
        Check(dup && dupText.StartsWith("3 sets") && dupText.Contains("11.0 MB"), "Duplicates: expected 3 sets freeing 11.0 MB, got: " + dupText);

        // Largest files: 6 files of 1 MB or more (the small text files may also show).
        Click(app, "FindLargeFilesButton");
        var large = WaitText(app, "LargeFilesStatusText", t => t.Contains("Nothing was changed") || t.StartsWith("Could not"), TimeSpan.FromMinutes(2));
        var largeNames = RowNames(app, "LargeFileList");
        _seen.Add("Largest: " + Text(app, "LargeFilesStatusText") + " | first: " + string.Join(", ", largeNames.Take(4)));
        Check(large && largeNames.Count > 0 && largeNames[0].Contains("ubuntu.iso"), "Largest files: ubuntu.iso (40 MB) should be first; got " + string.Join(", ", largeNames.Take(3)));

        // Filter: Disk images only, then Not changed for a year: still ubuntu.iso.
        var kind = app.Find("LargeFileKindCombo")!.AsComboBox();
        kind.Select("Disk images");
        Thread.Sleep(1500);
        var images = RowNames(app, "LargeFileList");
        _seen.Add($"Disk images filter: index {kind.SelectedItem?.Name} status {Text(app, "LargeFilesStatusText")} rows {images.Count}");
        Check(Text(app, "LargeFilesStatusText").Contains("40.0 MB in total") && images.Count == 1, "Largest files: Disk images filter: " + Text(app, "LargeFilesStatusText"));
        kind.Select("All kinds");
        var age = app.Find("LargeFileAgeCombo")!.AsComboBox();
        age.Select("Not changed for a year");
        Thread.Sleep(1500);
        var old = RowNames(app, "LargeFileList");
        _seen.Add($"Year filter: {age.SelectedItem?.Name} status {Text(app, "LargeFilesStatusText")} rows {old.Count}");
        Check(Text(app, "LargeFilesStatusText").Contains("40.0 MB in total") && old.Count == 1, "Largest files: a-year filter: " + Text(app, "LargeFilesStatusText"));
        age.Select("Any age");

        // Similar photos: one group of 3.
        Click(app, "FindSimilarPhotosButton");
        var sim = WaitText(app, "DuplicatesHereStatusText", t => t.Contains("look alike") || t.StartsWith("Could not"), TimeSpan.FromMinutes(2));
        var simText = Text(app, "DuplicatesHereStatusText");
        _seen.Add("Similar photos: " + simText);
        Check(sim && simText.StartsWith("1 group of photos"), "Similar photos: expected 1 group, got: " + simText);

        // Leftovers: the generated Leftovers folder holds 2 empty folders (one a nest), an old
        // unfinished download and an old Office lock file. Only looked at; nothing is removed here.
        Click(app, "FindLeftoversButton");
        var tidy = WaitText(app, "TidyStatusText", t => t.Contains("Nothing was changed") || t.StartsWith("Could not"), TimeSpan.FromMinutes(2));
        var tidyGroups = (app.Find("TidyGroupsList", TimeSpan.FromSeconds(3))?.FindAllDescendants() ?? [])
            .Where(d => d.ControlType == FlaUI.Core.Definitions.ControlType.Text).Select(d => d.Name).ToList();
        _seen.Add("Leftovers here: " + Text(app, "TidyStatusText") + " | " + string.Join(" / ", tidyGroups));
        Check(tidy && tidyGroups.Any(g => g.Contains("2 empty folders")) && tidyGroups.Any(g => g.Contains("1 download that never finished"))
              && tidyGroups.Any(g => g.Contains("1 Office lock file")),
            "Leftovers here: expected 2 empty folders, 1 unfinished download and 1 Office lock file, got: " + string.Join(" / ", tidyGroups));
        Check(Directory.Exists(@"C:\DevStorageTest\Leftovers\old project\build\out"), "Leftovers here: something was removed while only looking");

        // Up goes back to C:\.
        Click(app, "MapUpButton");
        Thread.Sleep(1000);
        Check(Text(app, "DriveTrail").Length > 0 && !RowNames(app, "DriveRowsList").Any(n => n.Contains("Duplicates")), "Drive map: Up did not leave DevStorageTest");
    }

    private static List<string> RowNames(AppFixture app, string id)
    {
        var list = app.Find(id, TimeSpan.FromSeconds(3));
        if (list is null) return [];
        return list.FindAllChildren().Select(r =>
            string.Join(" ", r.FindAllDescendants().Where(d => d.ControlType == FlaUI.Core.Definitions.ControlType.Text).Select(d => d.Name))).ToList();
    }

    private static bool OpenRow(AppFixture app, string contains)
    {
        // The list builds only the rows on screen, so scroll through it as a person would.
        var list = app.Find("DriveRowsList", TimeSpan.FromSeconds(5));
        if (list is null) return false;
        var scroll = list.Patterns.Scroll.PatternOrDefault;
        AutomationElement? row = null;
        for (var p = 0.0; p <= 100 && row is null; p += 5)
        {
            if (scroll is { VerticallyScrollable.Value: true }) scroll.SetScrollPercent(-1, p);
            Thread.Sleep(150);
            row = list.FindAllChildren().FirstOrDefault(r =>
                r.FindAllDescendants().Any(d => d.Name.Equals(contains, StringComparison.Ordinal)));
            if (scroll is not { VerticallyScrollable.Value: true }) break;
        }
        if (row is null) return false;
        row.Patterns.ScrollItem.PatternOrDefault?.ScrollIntoView();
        var button = row.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button));
        if (button is not null) { button.AsButton().Invoke(); Thread.Sleep(1500); return true; }
        row.Patterns.SelectionItem.PatternOrDefault?.Select();
        row.DoubleClick();
        Thread.Sleep(1500);
        return true;
    }

    private void Comeback(AppFixture app)
    {
        app.ShowSection("NavHome");
        Click(app, "CheckComebackButton");
        var done = WaitText(app, "ComebackStatusText", t => t.Contains("Nothing was changed") || t.StartsWith("The drive could not"), TimeSpan.FromMinutes(3));
        var status = Text(app, "ComebackStatusText");
        // Totals only: sizes of the four parts, never a folder or file name.
        var parts = string.Join(" | ", (app.Find("ComebackList")?.FindAllChildren() ?? [])
            .Select(r => string.Join(" ", r.FindAllDescendants().Where(d => d.ControlType == FlaUI.Core.Definitions.ControlType.Text && d.Name.Length < 30).Select(d => d.Name))));
        _seen.Add("Can it come back: " + status + " || " + parts);
        Check(done && status.Contains("Nothing was changed"), "Can it come back: " + status);
        // The backup sentence names the owner's own folders and their sizes: checked, never recorded.
        Check(Text(app, "BackupStatusText").Length > 10, "Backups: no sentence shown");
    }

    private void Ask(AppFixture app)
    {
        app.ShowSection("NavHome");
        var box = app.Find("AskBox")!.AsTextBox();
        // Set through the box itself (its text-changed path still runs). Real keystrokes go to
        // whichever window has focus, which is not this one when someone is using the PC.
        box.Text = @"What is C:\Windows\WinSxS?";
        Thread.Sleep(300);
        _seen.Add("Ask box holds: " + box.Text);
        Click(app, "AskButton");
        var answered = WaitText(app, "AskAnswerText", t => t.StartsWith("WinSxS"), TimeSpan.FromSeconds(10));
        _seen.Add("Ask: " + Text(app, "AskAnswerText"));
        Check(answered && Text(app, "AskAnswerText").Contains("Leave to Windows"), "Ask: " + Text(app, "AskAnswerText"));
    }

    private void Apps(AppFixture app)
    {
        app.ShowSection("NavApps");
        Click(app, "ListAppsButton");
        var listed = WaitText(app, "AppsStatusText", t => t.Contains("listed in") || t.StartsWith("The list"), TimeSpan.FromMinutes(2));
        _seen.Add("Apps: " + Text(app, "AppsStatusText") + " | rows " + Rows(app, "AppsList"));
        Check(listed && Rows(app, "AppsList") > 0, "Apps: list did not fill: " + Text(app, "AppsStatusText"));
        _seen.Add("Leftovers: " + Text(app, "LeftoversStatusText"));

        Click(app, "ListStartupButton");
        var started = WaitText(app, "StartupStatusText", t => t.Contains("start when you sign in"), TimeSpan.FromSeconds(30));
        _seen.Add("Startup: " + Text(app, "StartupStatusText") + " | rows " + Rows(app, "StartupList"));
        Check(started && Rows(app, "StartupList") > 0, "Startup apps: no list: " + Text(app, "StartupStatusText"));
    }

    private void WindowsExtras(AppFixture app)
    {
        app.ShowSection("NavSystem");
        var done = WaitText(app, "SystemStatusText", t => t.Contains("was changed") && !t.StartsWith("Checking"), TimeSpan.FromMinutes(1));
        if (!done) { Click(app, "CheckSystemButton"); done = WaitText(app, "SystemStatusText", t => t.Contains("was changed"), TimeSpan.FromMinutes(1)); }
        _seen.Add("Windows extras: " + Text(app, "SystemStatusText") + " | items " + Rows(app, "SystemList") + " | disks " + Rows(app, "DiskList"));
        Check(done && Rows(app, "SystemList") > 0, "Windows extras: " + Text(app, "SystemStatusText"));
        Check(Rows(app, "DiskList") > 0, "Windows extras: no disks listed");
    }

    private void FreeSpace(AppFixture app)
    {
        app.ShowSection("NavFreeSpace");
        var before = Text(app, "CompressSummaryText");
        Click(app, "FindCompressibleButton");
        var done = WaitText(app, "CompressSummaryText", t => t != before && !t.StartsWith("Checking"), TimeSpan.FromMinutes(3));
        _seen.Add("Free space now: " + Text(app, "CompressSummaryText") + " | steps " + Rows(app, "CompressStepsList"));
        Check(done, "Free space now: never answered");
    }

    private void Reports(AppFixture app)
    {
        app.ShowSection("NavReports");
        Click(app, "ShowReportsButton");
        var done = WaitText(app, "StatusText", t => t.StartsWith("Reports ready"), TimeSpan.FromMinutes(2));
        var text = Text(app, "ReportsText");
        _seen.Add("Reports: " + text.Length + " characters; starts '" + text[..Math.Min(80, text.Length)].Replace("\n", " ") + "'");
        Check(done && text.Length > 100, "Reports: empty or never ready: " + Text(app, "StatusText"));
    }

    private void Settings(AppFixture app)
    {
        app.ShowSection("NavSettings");
        _seen.Add("Settings explanation: " + Text(app, "SettingsExplanationText").Replace("\n", " / "));
        // The cache limits are on their own tab (redesign); the autopilot switches on the first one.
        app.Find("CachesSettingsTab")!.AsListBoxItem().Select();
        Thread.Sleep(300);
        _seen.Add("Gradle: " + Text(app, "GradleLimitText") + " | Docker: " + Text(app, "DockerLimitText"));
        app.Find("AgentsSettingsTab")!.AsListBoxItem().Select();
        Thread.Sleep(300);

        // Turn autopilot on with an impossible floor: the form must refuse it.
        var autopilot = app.Find("AutopilotToggle")!.AsToggleButton();
        if (autopilot.ToggleState != FlaUI.Core.Definitions.ToggleState.On) autopilot.Toggle();
        var floor = app.Find("AutopilotFloorBox")!.AsTextBox();
        floor.Text = "999999";
        Click(app, "SaveSettingsButton");
        Thread.Sleep(800);
        var problems = Text(app, "SettingsProblemsText");
        _seen.Add("Settings impossible floor: " + problems);
        Check(problems.Contains("Choose a smaller number"), "Settings: an impossible floor was not refused: " + problems);

        // A sensible floor saves into the test's own data folder.
        floor.Text = "50";
        Click(app, "SaveSettingsButton");
        Thread.Sleep(800);
        var policy = Path.Combine(app.DataDirectory, "policy.json");
        Check(File.Exists(policy) && File.ReadAllText(policy).Contains("autopilotFloorBytes"), "Settings: saving did not write the policy file");
        _seen.Add("Settings saved: " + Text(app, "StatusText"));
        autopilot.Toggle();
        Click(app, "SaveSettingsButton");
    }
}
