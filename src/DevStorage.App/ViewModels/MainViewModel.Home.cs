using System.Globalization;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;
using Wpf.Ui.Controls;

namespace DevStorage.App.ViewModels;

/// <summary>One arc of the drive ring, coloured, with its legend line.</summary>
public sealed record RingArcViewModel(string PathData, string Colour, string Label, string Size);

/// <summary>One recommendation card: what, why, and one action.</summary>
public sealed record RecommendationCardViewModel(
    RecommendationKind Kind, string Title, string Detail, string ActionLabel, SymbolRegular Icon, string Accent)
{
    /// <summary>What a screen reader says for this card.</summary>
    public override string ToString() => Title;
}

/// <summary>
/// The home page: the drive as a ring, one sentence about its health, one Smart
/// Scan that checks everything, and a short list of what is worth doing, like
/// CleanMyMac's Smart Care. Every card leads to the same confirmations and
/// safety rules as doing it by hand; nothing here acts on its own.
/// </summary>
public sealed partial class MainViewModel
{

    public const double RingSize = 220;
    public const double RingThickness = 22;

    private static readonly Dictionary<string, string> RingColours = new()
    {
        ["safe"] = "#FF5CC98A", ["models"] = "#FFA992EC", ["containers"] = "#FF6AAFEA",
        ["dev"] = "#FFE3B25C", ["found"] = "#FFE68A8A", ["other"] = "#FF8C96A6", ["free"] = "#40808080"
    };

    public ObservableCollection<RingArcViewModel> RingArcs { get; } = [];
    public ObservableCollection<RingArcViewModel> RingLegend { get; } = [];
    public ObservableCollection<RecommendationCardViewModel> RecommendationCards { get; } = [];

    [ObservableProperty] private string _homeFreeText = "";
    [ObservableProperty] private string _homeFreeDetail = "";
    [ObservableProperty] private string _homeHealthLine = "";

    /// <summary>What is filling the drive, under the headline; empty when it is not filling.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHomeHealthDetail))]
    private string _homeHealthDetail = "";

    public bool HasHomeHealthDetail => HomeHealthDetail.Length > 0;
    [ObservableProperty] private bool _isSmartScanning;
    [ObservableProperty] private string _smartScanStep = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSmartScanIntro))]
    private bool _hasSmartScanned;

    /// <summary>The paragraph about Smart Scan, until the first one; not while the welcome already says it.</summary>
    public bool ShowSmartScanIntro => !HasSmartScanned && !ShowWelcome;

    partial void OnShowWelcomeChanged(bool value) => OnPropertyChanged(nameof(ShowSmartScanIntro));

    private IReadOnlyList<StartupApp> _startupApps = [];
    private int? _daysUntilFull;

    /// <summary>Why the drive is filling, from the scan history; null until there is enough.</summary>
    private DevStorage.Core.History.FillCauseResult? _fillCause;

    /// <summary>"Growing fastest: Teams cache (+2.1 GB a week)." or, when the space went elsewhere, saying so.</summary>
    private string FillCauseSentence()
    {
        if (_fillCause is not { } c) return "";
        var parts = new List<string>();
        if (c.Causes.Count > 0)
            parts.Add(Localizer.F("Growing fastest: {0}.", string.Join(", ",
                c.Causes.Select(g => Localizer.F("{0} (+{1} a week)", Localizer.T(g.DisplayName), LocationRowViewModel.FormatSize(g.BytesPerWeek))))));
        if (c.MostlyElsewhere)
            parts.Add(Localizer.T("Most of the space went to your own files or other programs; Drive map with Show what grew shows where."));
        return string.Join(" ", parts);
    }

    /// <summary>The system drive's size and free space; replaceable for tests.</summary>
    public Func<DriveCapacity?> ReadSystemDrive { get; init; } = () =>
        new DriveCapacityReader().ForPath(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? @"C:\");

    public bool HasRecommendations => RecommendationCards.Count > 0;

    private bool CanSmartScan() => !IsSmartScanning && !IsScanning;
    partial void OnIsSmartScanningChanged(bool value) => SmartScanCommand.NotifyCanExecuteChanged();

    /// <summary>Cancels the Smart Scan in progress (its own scan, and the wait for app updates); null when none runs.</summary>
    private CancellationTokenSource? _smartCts;

    /// <summary>Which Smart Scan is current, so a late step from an earlier one changes nothing.</summary>
    private int _smartScanGeneration;

    /// <summary>
    /// Checks everything, then shows what is worth doing. The scan comes first (Smart Care needs its rows); the
    /// checks that need nothing from each other (apps, Windows files, startup programs, memory and speed) run at
    /// the same time; the dashboard and Smart Care appear as soon as they are known. The one slow step, asking
    /// winget for app updates (often 20-60 seconds, sometimes minutes), starts right after the scan and finishes
    /// when it finishes: the card then gains its updates line. The command's task ends when everything has.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSmartScan))]
    private async Task SmartScanAsync()
    {
        IsSmartScanning = true;
        var generation = ++_smartScanGeneration;
        using var smart = new CancellationTokenSource();
        _smartCts = smart;
        try
        {
            SmartScanStep = Localizer.T("Checking for files that rebuild themselves...");
            await ScanAsync();
            Section = AppSection.Home;
            if (smart.IsCancellationRequested) return;

            // Started now, awaited last: nothing below waits for winget.
            var updates = CheckAppUpdatesWhenTheyComeAsync(generation, smart.Token);

            var apps = ListAppsAsync();
            var system = CheckSystemAsync();
            var startup = ListStartupAppsAsync();
            var slow = LoadSlowAsync();

            // The step line names the check still being waited for, in the order they usually finish.
            SmartScanStep = Localizer.T("Checking installed apps...");
            await apps;
            SmartScanStep = Localizer.T("Checking Windows files and disks...");
            await system;
            SmartScanStep = Localizer.T("Checking startup programs...");
            await startup;
            SmartScanStep = Localizer.T("Checking memory and speed...");
            await slow;
            if (smart.IsCancellationRequested) return;

            // The projects folder chosen before (Scan projects), so idle projects are part of the full check.
            // On its own, after the others: it shares the scan's cancel and busy state.
            if (RememberedProjectsFolder() is { } projects)
            {
                SmartScanStep = Localizer.T("Checking your projects...");
                await ScanProjectsInAsync(projects);
                Section = AppSection.Home;
                if (smart.IsCancellationRequested) return;
            }

            // Everything but app updates is known: show it. With a quick winget the updates are already in.
            BuildDashboard();
            BuildCare();
            HasSmartScanned = true;
            StatusText = FullCheckSummary();

            SmartScanStep = Localizer.T("Checking for app updates...");
            await updates;
        }
        finally
        {
            if (_smartCts == smart) _smartCts = null;
            SmartScanStep = "";
            IsSmartScanning = false;
            Section = AppSection.Home;
        }
    }

    /// <summary>
    /// The winget check, and when it ends after the rest of the Smart Scan has been shown, the Smart Care card is
    /// built again so its updates line appears; a result the person already has (CareResult) is kept. Returns when
    /// the check ends or the Smart Scan is cancelled; a check from a Smart Scan that was replaced changes nothing.
    /// </summary>
    private async Task CheckAppUpdatesWhenTheyComeAsync(int generation, CancellationToken ct)
    {
        try
        {
            await CheckAppUpdatesAsync().WaitAsync(ct);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            DevStorage.Core.Diagnostics.AppLog.Warn($"App update check skipped: {ex.Message}");
            return;
        }
        if (generation != _smartScanGeneration || !HasSmartScanned) return;
        var result = CareResult;
        BuildCare();
        CareResult = result;
    }

    /// <summary>Written once the first full check has started; replaceable for tests.</summary>
    public string FirstCheckMarkerPath { get; init; } = Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "first-check-started");

    /// <summary>What the first launch runs; the full check unless a test replaces it.</summary>
    public Func<Task>? FirstCheck { get; init; }

    /// <summary>How old the last scan may be before opening the window checks again by itself.</summary>
    public static readonly TimeSpan StaleCheckAge = TimeSpan.FromDays(7);

    /// <summary>
    /// On the very first launch, starts the full check by itself: it only reads, and a new user then sees what
    /// is worth doing instead of an empty page. The marker is written first, so it never runs twice, even after a crash.
    /// Someone coming back after a week or more gets the same read-only check, so Home shows today's drive, not last week's.
    /// </summary>
    public async Task StartFirstCheckIfNewAsync()
    {
        var firstLaunch = !File.Exists(FirstCheckMarkerPath);
        if (firstLaunch)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FirstCheckMarkerPath)!);
                File.WriteAllText(FirstCheckMarkerPath, UtcNow().ToString("o"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        }
        // "Scanned before" means the history holds a scan, not that history.db exists: the window creates that file
        // on every start, so testing for the file meant the first check never ran for anyone. Someone updating from
        // an earlier version has scanned before: no surprise scan for them unless that scan is a week old.
        try
        {
            var latest = await HistoryAsync() is { } store ? await store.GetLatestAsync() : null;
            if (latest is null ? !firstLaunch : UtcNow() - latest.TakenAtUtc < StaleCheckAge) return;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return; }   // unreadable history: no surprise scan
        if (FirstCheck is { } check) await check();
        else if (SmartScanCommand.CanExecute(null)) await SmartScanCommand.ExecuteAsync(null);
    }

    /// <summary>One sentence after the full check: everything it looked at, and how many things are worth doing.</summary>
    internal string FullCheckSummary()
    {
        var found = RecommendationCards.Count + (HasSlow ? SlowText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length : 0);
        return Localizer.T("Checked the drive, caches, AI models, apps, Windows files, disk health, startup programs, updates, memory and speed.") + " " +
            (found == 0
                ? Localizer.T("Nothing needs doing now.")
                : Localizer.N(found, "{0} thing is worth doing: see below.", "{0} things are worth doing: see below.")) + " " +
            Localizer.T("Nothing was changed.");
    }

    /// <summary>Fills the ring and health line from the drive alone, so home is never empty.</summary>
    public void RefreshHome()
    {
        var drive = ReadSystemDrive();
        if (drive is null) return;

        // The same overview the CLI and agents get (Core); the window only colours and words it.
        // Before any scan the location table only ever filters results, and there are none: no need to wait for it.
        var overview = DevStorage.Core.Reporting.StorageOverview.Build(drive, _lastResults, _lastResults.Count == 0 ? [] : Locations);
        var used = overview.UsedBytes;
        (string Key, long Bytes, string Label)[] parts = overview.Slices.Select(s => s.Part switch
        {
            DevStorage.Core.Reporting.OverviewPart.SafeToClear => ("safe", s.Bytes, Localizer.T("Caches that rebuild themselves")),
            DevStorage.Core.Reporting.OverviewPart.AiModels => ("models", s.Bytes, Localizer.T("AI models")),
            DevStorage.Core.Reporting.OverviewPart.Containers => ("containers", s.Bytes, Localizer.T("Containers and virtual disks")),
            DevStorage.Core.Reporting.OverviewPart.DeveloperTools => ("dev", s.Bytes, Localizer.T("Editors and project files")),
            DevStorage.Core.Reporting.OverviewPart.OtherCaches => ("found", s.Bytes, Localizer.T("Other caches and tools")),
            DevStorage.Core.Reporting.OverviewPart.WindowsAppsAndFiles => ("other", s.Bytes, overview.HasScan ? Localizer.T("Windows, apps and your files") : Localizer.T("Used")),
            _ => ("free", s.Bytes, Localizer.T("Free"))
        }).ToArray();

        RingArcs.Clear();
        RingLegend.Clear();
        foreach (var arc in DriveRing.Layout(parts.Select(p => (p.Key, p.Bytes)).ToList(), drive.TotalBytes, RingSize, RingThickness))
        {
            var label = parts.First(p => p.Key == arc.Key).Label;
            var row = new RingArcViewModel(arc.PathData, RingColours[arc.Key], label, LocationRowViewModel.FormatSize(arc.Bytes));
            RingArcs.Add(row);
            RingLegend.Add(row);
        }

        HomeFreeText = LocationRowViewModel.FormatSize(drive.FreeBytes);
        HomeFreeDetail = Localizer.F("free of {0}", LocationRowViewModel.FormatSize(drive.TotalBytes));

        var percentFull = drive.TotalBytes > 0 ? (int)Math.Round(100.0 * used / drive.TotalBytes) : 0;
        var filling = !HasDiskAttention && _daysUntilFull is <= 365;
        HomeHealthLine = HasDiskAttention
            ? Localizer.T("A disk needs attention: back up your files soon.")
            : filling
                ? Localizer.F("{0}% full. At this pace it is full in about {1} days.", percentFull, _daysUntilFull!.Value)
                : Localizer.F("{0}% full. Disks look healthy.", percentFull);
        HomeHealthDetail = filling ? FillCauseSentence() : "";
    }

    /// <summary>The clearable unused part of package caches, measured in the background after a scan (a few seconds).</summary>
    private long _unusedCacheBytes;
    private bool _measuringUnusedCaches;

    /// <summary>
    /// Measured at most every ten minutes for the whole app: Home is rebuilt often, and walking a large cache takes
    /// seconds. Replaceable for tests, which must not walk this PC's caches.
    /// </summary>
    public Func<long> UnusedCacheBytes { get; init; } = () =>
    {
        lock (UnusedCacheGate)
        {
            if (_unusedCacheMeasuredUtc is { } at && DateTime.UtcNow - at < TimeSpan.FromMinutes(10)) return _unusedCacheMeasured;
            _unusedCacheMeasured = KeptCacheAges()
                .Where(a => DevStorage.Core.Analysis.CacheStaleness.PartlyClearable.Contains(a.LocationId)).Sum(a => a.StaleBytes);
            _unusedCacheMeasuredUtc = DateTime.UtcNow;
            return _unusedCacheMeasured;
        }
    };
    private static readonly object UnusedCacheGate = new();

    /// <summary>Editor extension folders no profile uses, measured with the unused cache parts; replaceable for tests.</summary>
    public Func<long> EditorLeftoverBytes { get; init; } = () =>
    {
        lock (UnusedCacheGate)
        {
            if (_editorMeasuredUtc is { } at && DateTime.UtcNow - at < TimeSpan.FromMinutes(10)) return _editorMeasured;
            _editorMeasured = DevStorage.Core.Analysis.EditorExtensionLeftovers.Find().Sum(l => l.Bytes);
            _editorMeasuredUtc = DateTime.UtcNow;
            return _editorMeasured;
        }
    };
    private static long _editorMeasured;
    private static DateTime? _editorMeasuredUtc;
    private long _editorLeftoverBytes;
    private static long _unusedCacheMeasured;
    private static DateTime? _unusedCacheMeasuredUtc;

    private async Task MeasureUnusedCachesAsync()
    {
        if (_measuringUnusedCaches) return;
        _measuringUnusedCaches = true;
        try
        {
            var bytes = await Task.Run(UnusedCacheBytes);
            var editors = await Task.Run(EditorLeftoverBytes);
            if (bytes != _unusedCacheBytes || editors != _editorLeftoverBytes)
            {
                _unusedCacheBytes = bytes;
                _editorLeftoverBytes = editors;
                BuildDashboard();
            }
        }
        finally { _measuringUnusedCaches = false; }
    }

    private void BuildDashboard()
    {
        // Only on this PC's real scan: tests use stand-in scanners and must not walk real caches.
        if (_unusedCacheBytes == 0 && !_measuringUnusedCaches && _scanner is DevStorage.Core.Scanning.KnownLocationScanner) MeasureUnusedCachesAsync().Forget("Unused cache measure");
        var unused = AppRows.Where(r => r.App.LastUsedUtc is { } u && DateTime.UtcNow - u > TimeSpan.FromDays(180)).ToList();
        var facts = new SmartScanFacts
        {
            SafeCacheBytes = Rows.Where(r => r.CanDelete).Sum(r => r.SizeBytes),
            SafeCacheCount = Rows.Count(r => r.CanDelete),
            UnusedAppBytes = unused.Sum(r => r.App.SizeBytes),
            UnusedAppCount = unused.Count,
            WindowsFreeableBytes = SystemRows.Where(r => r.Item.CountsAsFreeable && r.HasAction && r.Item.Id != "recycle-bin").Sum(r => r.Item.SizeBytes ?? 0),
            RecycleBinBytes = SystemRows.Where(r => r.Item.Id == "recycle-bin").Sum(r => r.Item.SizeBytes ?? 0),
            UnusedCachePartBytes = _unusedCacheBytes,
            EditorLeftoverBytes = _editorLeftoverBytes,
            IdleProjectBytes = Projects.Where(p => p.IsIdleProject).Sum(p => p.Artifact.SizeBytes),
            IdleProjectCount = Projects.Where(p => p.IsIdleProject).Select(p => p.ProjectPath).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            AiModelBytes = Rows.Where(r => r.Category == nameof(ArtifactCategory.AiModels)).Sum(r => r.SizeBytes),
            LeftoverBytes = LeftoverRows.Sum(r => r.Bytes),
            LeftoverCount = LeftoverRows.Count,
            StartupOnCount = _startupApps.Count(a => a.State == StartupState.On),
            DiskNeedsAttention = HasDiskAttention,
            DaysUntilFull = _daysUntilFull,
            UnbackedBytes = _unbackedBytes,
            UpdateRoom = _updateRoom
        };

        RecommendationCards.Clear();
        foreach (var r in Recommendations.Build(facts)) RecommendationCards.Add(Card(r));
        OnPropertyChanged(nameof(HasRecommendations));
        RefreshHomeTabs();
        LoadWeekAsync().Forget("This week card");
        LoadSlowAsync().Forget("Why slow card");
        RefreshHome();
    }

    private RecommendationCardViewModel Card(Recommendation r)
    {
        var size = LocationRowViewModel.FormatSize(r.Bytes);
        return r.Kind switch
        {
            RecommendationKind.UpdateRoom => r.Bytes > 0
                ? new(r.Kind, Localizer.F("Windows Update needs {0} more free space", size),
                    Localizer.T("An update could not install because the drive was full. Security fixes wait until there is room."), Localizer.T("Make room"), SymbolRegular.ArrowSync24, "#FFE0A030")
                : new(r.Kind, Localizer.T("Try Windows Update again: there is room now"),
                    Localizer.T("An update could not install earlier because the drive was full."), Localizer.T("Open Windows Update"), SymbolRegular.ArrowSync24, "#FF6AAFEA"),
            RecommendationKind.DiskHealth => new(r.Kind, Localizer.T("A disk needs attention"),
                Localizer.T("Windows reports a problem with a disk. Back up your files soon."), Localizer.T("See disks"), SymbolRegular.Warning24, "#FFE0A030"),
            RecommendationKind.Backup => r.Count == 1
                ? new(r.Kind, Localizer.F("Back up {0} now: a disk reports problems", size),
                    Localizer.T("Your own folders have no backup the app can see, and Windows reports a problem with a disk."), Localizer.T("Set up backup"), SymbolRegular.ShieldError24, "#FFE0A030")
                : new(r.Kind, Localizer.F("{0} of your files has no backup the app can see", size),
                    Localizer.T("Turn on OneDrive folder backup or File History, or copy them to another drive."), Localizer.T("Set up backup"), SymbolRegular.Shield24, "#FFE3B25C"),
            RecommendationKind.FillingUp => new(r.Kind, Localizer.F("Your drive may be full in about {0} days", r.Count),
                FillCauseSentence() is { Length: > 0 } cause ? cause : Localizer.T("See what is taking the space."), Localizer.T("See"), SymbolRegular.ArrowTrending24, "#FFE68A8A"),
            RecommendationKind.SafeCaches => new(r.Kind, Localizer.F("You can free {0}", size),
                Localizer.N(r.Count, "{0} cache rebuilds by itself. It goes to the Recycle Bin first.", "{0} caches rebuild by themselves. They go to the Recycle Bin first."), Localizer.T("Clean"), SymbolRegular.Sparkle24, "#FF5CC98A"),
            RecommendationKind.WindowsExtras => new(r.Kind, Localizer.F("{0} in Windows files you can reduce", size),
                Localizer.T("Hibernation file, old updates and more, each with Windows' own tool."), Localizer.T("Review"), SymbolRegular.Window24, "#FF6AAFEA"),
            RecommendationKind.RecycleBin => new(r.Kind, Localizer.F("Empty the Recycle Bin to free {0}", size),
                Localizer.T("What was cleared and what you deleted wait there; the space comes back only when it is emptied. Look first: emptying cannot be undone."),
                Localizer.T("Open the Recycle Bin"), SymbolRegular.Delete24, "#FF5CC98A"),
            RecommendationKind.UnusedCacheParts => new(r.Kind, Localizer.F("{0} of package caches nothing has used for 90 days", size),
                Localizer.T("Old versions in npm, pip and other caches. Clear just that part; what your projects use stays."), Localizer.T("Review"), SymbolRegular.Box24, "#FF5CC98A"),
            RecommendationKind.IdleProjects => new(r.Kind, Localizer.N(r.Count, "{0} project unchanged for six months", "{0} projects unchanged for six months"),
                Localizer.F("Their build folders take {0}. Clear them, or hibernate a project you may want again.", size), Localizer.T("Review"), SymbolRegular.FolderZip24, "#FFE3B25C"),
            RecommendationKind.EditorLeftovers => new(r.Kind, Localizer.F("{0} of old editor extensions", size),
                Localizer.T("Versions VS Code, Cursor or Windsurf kept after updates. No profile uses them; remove them from Reports."), Localizer.T("Review"), SymbolRegular.PuzzlePiece24, "#FFE3B25C"),
            RecommendationKind.UnusedApps => new(r.Kind, Localizer.N(r.Count, "{0} app not used for 6 months", "{0} apps not used for 6 months"),
                Localizer.F("They take {0}. Uninstall the ones you no longer need.", size), Localizer.T("Review"), SymbolRegular.Apps24, "#FFA992EC"),
            RecommendationKind.AiModels => new(r.Kind, Localizer.F("{0} of AI models", size),
                Localizer.T("Remove models you no longer use with the tool that downloaded them."), Localizer.T("Review"), SymbolRegular.BrainCircuit24, "#FFA992EC"),
            RecommendationKind.Leftovers => new(r.Kind, Localizer.N(r.Count, "{0} folder left by an uninstalled app", "{0} folders left by uninstalled apps"),
                Localizer.F("{0} you may no longer need.", size), Localizer.T("Review"), SymbolRegular.FolderOpen24, "#FFE3B25C"),
            _ => new(r.Kind, Localizer.N(r.Count, "{0} program starts when you sign in", "{0} programs start when you sign in"),
                Localizer.T("Fewer startup programs make signing in faster."), Localizer.T("Review"), SymbolRegular.Rocket24, "#FF7FD1D1")
        };
    }

    /// <summary>Each card leads to the same place, and the same questions, as doing it by hand.</summary>
    [RelayCommand]
    private async Task OpenRecommendation(RecommendationCardViewModel? card)
    {
        switch (card?.Kind)
        {
            case RecommendationKind.SafeCaches:
                await CleanAllSafeCommand.ExecuteAsync(null);
                break;
            case RecommendationKind.DiskHealth or RecommendationKind.WindowsExtras:
                Section = AppSection.WindowsExtras;
                break;
            case RecommendationKind.UnusedApps or RecommendationKind.Leftovers or RecommendationKind.Startup:
                Section = AppSection.Apps;
                break;
            case RecommendationKind.AiModels or RecommendationKind.FillingUp or RecommendationKind.IdleProjects:
                Section = AppSection.Overview;
                break;
            case RecommendationKind.UpdateRoom when _updateRoom is { ShortfallBytes: > 0 } need:
                // Free space now, with the amount filled in: the same plan and questions as typing it there.
                FreeTargetGb = Math.Ceiling(need.ShortfallBytes / (1024.0 * 1024 * 1024)).ToString(CultureInfo.CurrentCulture);
                Section = AppSection.FreeSpace;
                await PlanFreeTargetCommand.ExecuteAsync(null);
                break;
            case RecommendationKind.UpdateRoom:
                if (!StartProgram("ms-settings:windowsupdate", "")) StatusText = Localizer.F("Could not open {0}.", "ms-settings:windowsupdate");
                break;
            case RecommendationKind.UnusedCacheParts or RecommendationKind.EditorLeftovers:
                await ShowReportsCommand.ExecuteAsync(null);
                break;
            case RecommendationKind.RecycleBin:
                // Windows' own Recycle Bin: the person looks and empties it there; Sparewise never empties it.
                if (!StartProgram("explorer.exe", "shell:RecycleBinFolder")) StatusText = Localizer.F("Could not open {0}.", "shell:RecycleBinFolder");
                break;
            case RecommendationKind.Backup:
                // Windows' own backup settings: OneDrive folder backup and Windows Backup.
                if (!StartProgram("ms-settings:backup", "")) StatusText = Localizer.F("Could not open {0}.", "ms-settings:backup");
                break;
        }
    }
}
