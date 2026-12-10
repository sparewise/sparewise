using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace DevStorage.UiTests;

/// <summary>
/// The redesign, walked through the real window: every page, every sub-tab, and the controls each tab must show.
/// Sub-tabs that appear only when there is something to show (Set aside, Recommended...) are checked when present.
/// </summary>
[Collection("App")]
public sealed class RedesignTabsTests(AppFixture app)
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(3);

    private bool Present(string id) => app.Find(id, Short) is not null;

    private void Open(string tab) => app.ShowSection(tab);

    /// <summary>Opens a sub-tab when it is offered; false when the page has nothing for it right now.</summary>
    private bool OpenIfOffered(string tab)
    {
        var item = app.Find(tab, Short);
        if (item is null || item.IsOffscreen) return false;
        item.Patterns.SelectionItem.Pattern.Select();
        Thread.Sleep(300);
        return true;
    }

    private void Expect(string tab, params string[] ids)
    {
        foreach (var id in ids)
            Assert.True(Present(id), $"{tab}: {id} is missing.");
    }

    /// <summary>Presses a button once it is enabled: a page may still be busy with what it started by itself.</summary>
    private void Press(string id)
    {
        Assert.True(AppFixture.WaitUntil(() => app.Find(id, TimeSpan.FromSeconds(1))?.IsEnabled == true, TimeSpan.FromMinutes(3)), id + " never became enabled.");
        app.Find(id)!.AsButton().Invoke();
    }

    private void WaitIdle() => Assert.True(AppFixture.WaitUntil(
        () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
        TimeSpan.FromMinutes(6)), "The app never became idle.");

    [Fact]
    public void Home_every_sub_tab_shows_its_part()
    {
        WaitIdle();
        Open("NavHome");
        Expect("Home", "AskBox", "AskButton", "HomeTabs", "SmartScanButton", "HomeFreeText");

        Open("HomeComebackTab");
        Expect("Can it come back?", "CheckComebackButton");   // its status line shows once checked (empty lines take no room)

        if (OpenIfOffered("HomeCareTab")) Expect("Smart Care", "DoCareButton", "CareResultText");
        if (OpenIfOffered("HomeRecommendedTab")) Expect("Recommended", "RecommendationList");

        Open("HomeLiveTab");
        Expect("Right now", "LiveCpuText", "LiveMemoryText", "LiveDriveText", "LiveNetworkText");
        Assert.True(AppFixture.WaitUntil(() => app.Find("LiveCpuText", Short)?.Name.Length > 0, TimeSpan.FromSeconds(10)), "Right now: no reading.");

        Open("HomeOverviewTab");
        Expect("Overview", "SmartScanButton");
        Assert.True(Present("CheckComebackSummaryButton") || Present("OpenComebackButton"), "Overview: the Can it come back? card has no button.");
    }

    [Fact]
    public void What_is_using_space_every_sub_tab_shows_its_part()
    {
        WaitIdle();
        app.Find("ScanButton")!.AsButton().Invoke();
        WaitIdle();
        Assert.True(AppFixture.WaitUntil(
            () => { app.ShowAllItems(); return app.Find("ResultsList", TimeSpan.FromSeconds(1))?.AsListBox().Items.Length > 0; },
            TimeSpan.FromMinutes(3)), "All items: no rows after a scan.");

        Expect("Header", "ScanButton", "DeleteSelectedButton", "ScanProjectsButton", "FindDuplicatesButton", "ExportButton");
        Expect("Pinned map", "HeroHeadlineText", "StorageMap", "OverviewTabs");
        Expect("All items", "TotalFoundText", "ResultFilterBox", "SortByIdleCheckBox");

        // Choosing a row shows its details beside the list.
        app.Find("ResultsList")!.AsListBox().Items.First().Select();
        var details = AppFixture.Retry(() => app.Find("RowDetails", TimeSpan.FromSeconds(1)), TimeSpan.FromSeconds(10));
        Assert.NotNull(details);
        Assert.NotNull(AppFixture.Retry(() => details!.FindFirstDescendant(cf => cf.ByName("Copy path")), TimeSpan.FromSeconds(5)));

        // The filter narrows the list and clearing it brings the rows back.
        var filter = app.Find("ResultFilterBox")!.AsTextBox();
        var all = app.Find("ResultsList")!.AsListBox().Items.Length;
        filter.Text = "zzzz-nothing-matches";
        Assert.True(AppFixture.WaitUntil(() => app.Find("ResultsList")!.AsListBox().Items.Length < all, TimeSpan.FromSeconds(5)), "The filter did not narrow the list.");
        filter.Text = "";
        Assert.True(AppFixture.WaitUntil(() => app.Find("ResultsList")!.AsListBox().Items.Length == all, TimeSpan.FromSeconds(5)), "Clearing the filter did not bring the rows back.");

        if (OpenIfOffered("WorthDoingTab")) Expect("Worth doing", "ActionsHeading", "ActionsSummaryText");
        if (OpenIfOffered("ChangesTab")) Expect("Since the last scan", "ChangeSummaryText");
        if (OpenIfOffered("ExtrasTab"))
            Assert.True(Present("VirtualDisksHeading") || Present("ProjectsSummaryText") || Present("DuplicatesSummaryText"),
                "Projects, disks and copies: the tab is offered but shows nothing.");

        app.ShowAllItems();
        Expect("All items again", "ResultsList");
    }

    [Fact]
    public void Drive_map_tools_are_there()
    {
        WaitIdle();
        Open("NavDriveMap");
        Expect("Drive map", "MapDriveCombo", "MapDriveButton", "MapFolderButton", "DriveMapStatusText");
    }

    [Fact]
    public void Installed_apps_every_sub_tab_shows_its_part()
    {
        WaitIdle();
        Open("NavApps");
        Expect("Installed apps", "ListAppsButton", "CheckAppUpdatesButton", "UninstallSelectedButton", "AppsTabs");
        Press("ListAppsButton");
        Assert.True(AppFixture.WaitUntil(() => app.Find("AppsList", TimeSpan.FromSeconds(1))?.AsListBox().Items.Length > 0, TimeSpan.FromMinutes(2)),
            "All apps: the list stayed empty.");

        Open("AppUpdatesTab"); Expect("Updates", "CheckAppUpdatesButton");   // its status line shows once checked
        Open("StartupTab"); Expect("Start at sign-in", "ListStartupButton", "OpenStartupSettingsButton", "MeasureStartupButton", "StartupStatusText");
        Open("LeftBehindTab"); Expect("Left behind", "LeftoversStatusText", "UsedInstallersStatusText");
        Open("GamesToolsTab"); Expect("Games and tools", "NpmStatusText");   // the games status line shows once listed
        Open("AllAppsTab"); Expect("All apps", "AppsList");
    }

    [Fact]
    public void Windows_extras_every_sub_tab_shows_its_part()
    {
        WaitIdle();
        Open("NavSystem");
        Press("CheckSystemButton");
        Assert.True(AppFixture.WaitUntil(() => (app.Find("SystemStatusText", TimeSpan.FromSeconds(1))?.Name ?? "").Length > 0, TimeSpan.FromMinutes(2)),
            "Windows extras: the check never answered.");

        Open("SystemSummaryTab"); Expect("Summary", "JunkStatusText", "SystemList");
        Open("ExtensionsTab"); Expect("Browser extensions", "ExtensionsStatusText");
        Open("SystemSummaryTab");
    }

    [Fact]
    public void Free_space_now_every_sub_tab_shows_its_part()
    {
        WaitIdle();
        Open("NavFreeSpace");
        Expect("Free space now", "FindCompressibleButton", "FreeTabs");

        Open("ShrinkTab"); Expect("Shrink unused folders", "CompressSummaryText", "CompressButton", "UndoCompressionButton");
        Open("FreeTargetTab"); Expect("Free a set amount", "FreeTargetBox", "PlanFreeTargetButton");
        OpenIfOffered("MoveFoldersTab");
        OpenIfOffered("WslTab");
        OpenIfOffered("HeldTab");
        Open("ShrinkTab");
    }

    [Fact]
    public void Reports_every_report_opens()
    {
        WaitIdle();
        Open("NavReports");
        Press("ShowReportsButton");
        Assert.True(AppFixture.WaitUntil(() => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name.StartsWith("Reports ready") == true, TimeSpan.FromMinutes(2)),
            "Reports never became ready.");

        var list = app.Find("ReportsText")!.AsListBox();
        Assert.True(list.Items.Length > 0, "No reports listed.");
        foreach (var report in list.Items)
        {
            report.Select();
            Assert.True(AppFixture.WaitUntil(() => report.AsListBoxItem().IsSelected, TimeSpan.FromSeconds(3)), "A report could not be chosen.");
        }
    }

    [Fact]
    public void Settings_every_sub_tab_shows_its_part_and_save_stays_in_view()
    {
        WaitIdle();
        Open("NavSettings");
        Open("AgentsSettingsTab"); Expect("Autopilot and AI agents", "AutopilotToggle", "AgentsToggle", "SaveSettingsButton");
        Open("ConnectSettingsTab"); Expect("Connect AI assistants", "CopyCodexButton", "SaveSettingsButton");
        Open("CachesSettingsTab"); Expect("Caches and protected folders", "GradleLimitText", "OpenStorageSenseButton", "QuitCleanToggle", "NeverTouchList", "SaveSettingsButton");
        Open("AppSettingsTab"); Expect("App", "LanguageCombo", "ThemeCombo", "StartAtSignInToggle", "AutoUpdateCombo", "AutoUpdateNoteText", "SaveSettingsButton", "CloseSettingsButton");
        Open("AgentsSettingsTab");
    }

    [Fact]
    public void Automatic_updates_pause_says_when_they_come_back_and_off_stays_off()
    {
        WaitIdle();
        Open("NavSettings");
        Open("AppSettingsTab");
        var combo = app.Find("AutoUpdateCombo")!.AsComboBox();
        var file = Path.Combine(app.DataDirectory, "updates.json");
        string Note() => app.Find("AutoUpdateNoteText")!.Name;
        try
        {
            combo.Select(1);
            Assert.True(AppFixture.WaitUntil(() => Note().Contains("turn back on by themselves"), TimeSpan.FromSeconds(3)), "Pause note: " + Note());
            Assert.True(AppFixture.WaitUntil(() => File.Exists(file) && File.ReadAllText(file).Contains("pausedUntilUtc\":\"20"), TimeSpan.FromSeconds(3)),
                "The pause end was not saved.");

            combo.Select(2);
            Assert.True(AppFixture.WaitUntil(() => Note().Contains("Nothing is checked or downloaded"), TimeSpan.FromSeconds(3)), "Off note: " + Note());
            Assert.True(AppFixture.WaitUntil(() => File.ReadAllText(file).Contains("pausedUntilUtc\":null"), TimeSpan.FromSeconds(3)),
                "Off left a pause behind: " + File.ReadAllText(file));
        }
        finally
        {
            combo.Select(0);
            Open("AgentsSettingsTab");
        }
    }

    [Fact]
    public void Sidebar_help_share_and_rate_work()
    {
        WaitIdle();
        Expect("Sidebar", "DetailedViewToggle", "HelpMenuButton", "ShareMenuButton", "RateInStoreMenuButton");

        AutomationElement? InMenu(string by, bool byName = false) => AppFixture.Retry(
            () => app.Automation.GetDesktop().FindFirstDescendant(cf => byName ? cf.ByName(by) : cf.ByAutomationId(by)), TimeSpan.FromSeconds(5));

        app.Find("HelpMenuButton")!.AsButton().Invoke();
        Assert.NotNull(InMenu("OpenWelcomeButton"));
        Assert.NotNull(InMenu("CheckForUpdatesButton"));
        Keyboard.Press(VirtualKeyShort.ESCAPE);

        app.Find("ShareMenuButton")!.AsButton().Invoke();
        Assert.NotNull(InMenu("Copy link", byName: true));
        Assert.NotNull(InMenu("WhatsApp", byName: true));
        Keyboard.Press(VirtualKeyShort.ESCAPE);
    }
}
