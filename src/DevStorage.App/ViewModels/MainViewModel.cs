using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Advice;
using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IKnownLocationScanner _scanner;
    private readonly Lazy<Task<ISnapshotStore?>> _history;
    private readonly IClipboard _clipboard;
    private readonly IProjectScanner _projectScanner;
    private readonly Task<IReadOnlyList<ArtifactLocation>> _locationsTask;

    /// <summary>
    /// The known locations. Finding them looks on the disk for browser and Electron caches (about three quarters
    /// of a second), so they are found on a background thread from the moment the view model is made; the window
    /// does not wait for them. A scan awaits them; the few synchronous readers (explaining a folder, a verdict at
    /// deletion) are reached by a person's action, long after they are ready, and wait only if not.
    /// </summary>
    private IReadOnlyList<ArtifactLocation> Locations => _locationsTask.GetAwaiter().GetResult();

    private static readonly object LocationsGate = new();
    private static (DateTime Utc, IReadOnlyList<ArtifactLocation> List)? _knownLocations;

    /// <summary>
    /// Finds the known locations, one discovery at a time. A second view model made in the same process within ten
    /// minutes (the window opened again from the notification area; tests) reuses the first's list instead of
    /// walking the browser and Electron cache folders again.
    /// </summary>
    private static IReadOnlyList<ArtifactLocation> DiscoverLocations()
    {
        lock (LocationsGate)
        {
            if (_knownLocations is { } known && DateTime.UtcNow - known.Utc < TimeSpan.FromMinutes(10)) return known.List;
            var list = CompositeLocationProvider.Default.GetLocations();
            _knownLocations = (DateTime.UtcNow, list);
            return list;
        }
    }
    private readonly LastAccessAvailability _lastAccess;
    private readonly IFolderPicker _folderPicker;
    private readonly IFileSaver _fileSaver;
    private readonly IConfirmation _confirmation;
    private IReadOnlyList<ScanResult> _lastResults = [];
    private CancellationTokenSource? _cts;

    public ObservableCollection<LocationRowViewModel> Rows { get; } = [];

    /// <summary>Places holding less than this free nothing worth a line: measured but not listed. The window sets 1 MB; the default lists every non-empty place.</summary>
    public long MinimumRowBytes { get; set; } = 1;
    public ObservableCollection<DeltaRowViewModel> Changes { get; } = [];
    public ObservableCollection<ProjectRowViewModel> Projects { get; } = [];

    // NotifyPropertyChangedFor updates the properties; the commands have to be
    // told separately or their buttons stay disabled after a scan finishes.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScan))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState), nameof(ShowAllItemsList))]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScanProjectsCommand))]
    [NotifyCanExecuteChangedFor(nameof(FindDuplicatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    [NotifyCanExecuteChangedFor(nameof(FindCompressibleCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowReportsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetAsideSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(SmartScanCommand))]
    private bool _isScanning;

    [ObservableProperty]
    private string _statusText = Localizer.T("Ready to scan.");

    /// <summary>False: largest first. True: longest unused (or unmodified) first.</summary>
    [ObservableProperty]
    private bool _sortByIdle;

    /// <summary>
    /// Says "unmodified" rather than "unused" when access times are not being
    /// recorded, matching the row labels, which say "modified" in that case.
    /// </summary>
    public string IdleSortLabel => _lastAccess == LastAccessAvailability.Enabled
        ? Localizer.T("Longest unused first")
        : Localizer.T("Longest unmodified first");

    partial void OnSortByIdleChanged(bool value) => ApplySort();

    /// <summary>Typed into the box above the list: rows whose name, path or category contain it stay visible.</summary>
    [ObservableProperty]
    private string _resultFilter = "";

    partial void OnResultFilterChanged(string value)
    {
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(Rows);
        view.Filter = string.IsNullOrWhiteSpace(value) ? null : o => o is LocationRowViewModel r && RowMatches(r, value.Trim());
    }

    /// <summary>A case-insensitive match on what the row shows: its name, folder and category.</summary>
    public static bool RowMatches(LocationRowViewModel row, string text) =>
        row.DisplayName.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        row.ResolvedPath.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        row.Category.Contains(text, StringComparison.OrdinalIgnoreCase);

    private void ApplySort()
    {
        // Rows with no date sort last: an unknown age is not an old one.
        var ordered = SortByIdle
            ? Rows.OrderBy(r => r.LastUsedUtc ?? DateTime.MaxValue).ThenByDescending(r => r.SizeBytes).ToList()
            : Rows.OrderByDescending(r => r.SizeBytes).ToList();

        for (var target = 0; target < ordered.Count; target++)
        {
            var current = Rows.IndexOf(ordered[target]);
            if (current != target) Rows.Move(current, target);
        }
    }

    [ObservableProperty]
    private int _progressValue;

    [ObservableProperty]
    private int _progressMaximum = 1;

    /// <summary>Em dash rather than empty: a blank number reads as a broken app
    /// rather than one that has not been run yet.</summary>
    [ObservableProperty]
    private string _totalFound = "—";

    [ObservableProperty]
    private string _driveSummary = "";

    [ObservableProperty]
    private string _usageCaveat = "";

    /// <summary>Shown only when the history supports a projection, which is rare
    /// early on and normal.</summary>
    [ObservableProperty]
    private string _forecastText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowForecastLine))]
    private bool _hasForecast;

    /// <summary>Home's drive card already says when the drive fills, so the line under the title is for the other pages.</summary>
    public bool ShowForecastLine => HasForecast && !IsHomeSection;

    [ObservableProperty]
    private string _duplicatesSummary = "";

    [ObservableProperty]
    private bool _hasDuplicates;

    public ObservableCollection<string> Duplicates { get; } = [];

    /// <summary>
    /// Virtual disks that grow and never shrink. Shown after a scan because on
    /// a developer machine this is routinely the largest single thing on disk,
    /// and the app used to say "no safe cleanup command" about it.
    /// </summary>
    public ObservableCollection<string> VirtualDisks { get; } = [];

    /// <summary>The ranked plan: what to do, best first.</summary>
    public ObservableCollection<ActionRowViewModel> Actions { get; } = [];

    [ObservableProperty]
    private string _actionsSummary = "";

    [ObservableProperty]
    private bool _hasActions;

    [ObservableProperty]
    private bool _hasVirtualDisks;

    /// <summary>True before the first scan, so the window can explain itself
    /// instead of presenting a large empty rectangle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState), nameof(ShowAllItemsList))]
    private bool _hasScanned;

    public bool ShowEmptyState => !HasScanned && !IsScanning;

    [ObservableProperty]
    private string _changeSummary = "";

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private string _projectsSummary = "";

    [ObservableProperty]
    private bool _hasProjects;

    public bool CanScan => !IsScanning;

    public MainViewModel(
        IKnownLocationScanner? scanner = null,
        ISnapshotStore? history = null,
        IClipboard? clipboard = null,
        IProjectScanner? projectScanner = null,
        IFolderPicker? folderPicker = null,
        IFileSaver? fileSaver = null,
        IConfirmation? confirmation = null)
    {
        // The scanner uses the locations found on that thread below, not a second search on the window's thread.
        _scanner = scanner ?? new KnownLocationScanner(() => _locationsTask.GetAwaiter().GetResult());
        _clipboard = clipboard ?? new SystemClipboard();
        _projectScanner = projectScanner ?? new ProjectScanner();
        // On its own thread, not the pool: the first scan waits for this, and a busy pool (many tests at once, or
        // a scan already fanning out) must not be able to hold the known locations back.
        _locationsTask = Task.Factory.StartNew(DiscoverLocations,
            CancellationToken.None, TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default);
        DriveSummary = DescribeDrives();
        RefreshHome();
        _lastAccess = LastAccessTracking.Detect();
        UsageCaveat = LastAccessTracking.Caveat(_lastAccess, Localizer.F);
        _folderPicker = folderPicker ?? new SystemFolderPicker();
        _fileSaver = fileSaver ?? new SystemFileSaver();
        _confirmation = confirmation ?? new SystemConfirmation();
        Rows.CollectionChanged += (_, _) => { RefreshOverview(); RefreshOverviewTabs(); };
        WatchSelection();
        InitUpdatePolicy();
        ReportSections.CollectionChanged += FollowReportSelection;
        AppUpdateRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(AppUpdatesTabLabel));
        ExtensionRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ExtensionsTabLabel));

        // History is best-effort: a locked or corrupt database must not stop the app from doing its primary job.
        // Opening it can wait up to 10 seconds for another writer (the notification-area copy saving a scan), so
        // it happens off the window's thread, the first time history is needed, and the window appears at once.
        _history = history is not null
            ? new(() => Task.FromResult<ISnapshotStore?>(history))
            : new(() => Task.Factory.StartNew(() =>
            {
                try { return OpenHistory(); }
                catch (Exception ex)
                {
                    AppLog.Error("Scan history unavailable; continuing without it", ex);
                    return (ISnapshotStore?)null;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default));   // may block up to 10 s: its own thread
    }

    /// <summary>Opens the scan history; replaceable for tests. Called once, on a background thread.</summary>
    public Func<ISnapshotStore?> OpenHistory { get; init; } = () => new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath);

    /// <summary>The scan history, opened on first use off the window's thread; null when it could not be opened.</summary>
    public Task<ISnapshotStore?> HistoryAsync() => _history.Value;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        Section = AppSection.Overview;
        IsScanning = true;
        Rows.Clear();
        Changes.Clear();
        HasChanges = false;
        ChangeSummary = "";
        TotalFound = "—";
        ProgressValue = 0;
        ProgressMaximum = (await _locationsTask).Count;

        _cts = new CancellationTokenSource();
        var started = DateTime.UtcNow;

        long runningTotal = 0;
        // Read once per scan: rows inside a never-touch folder are shown, never offered.
        var neverTouch = PersonsPolicy();

        // Progress<T> marshals to the UI thread, so rows can be added straight
        // from here. Showing each location the moment it finishes turns a blank
        // 17-second window into one that fills in as it works.
        var progress = new Progress<ScanProgress>(p =>
        {
            ProgressValue = p.Completed;
            StatusText = Localizer.F("Scanning {0}/{1}: {2}", p.Completed, p.Total, p.CurrentItem);

            if (p.Result is not { Exists: true } result || result.SizeBytes < MinimumRowBytes) return;

            var location = Locations.FirstOrDefault(l => l.Id == result.LocationId);
            if (location is null) return;

            var row = new LocationRowViewModel(result, location, _lastAccess, neverTouch);

            // Keep the list ordered by size as it grows, so the biggest finding
            // stays at the top rather than jumping around as results land.
            var index = 0;
            while (index < Rows.Count && Rows[index].SizeBytes >= result.SizeBytes) index++;
            Rows.Insert(index, row);

            runningTotal += result.SizeBytes;
            TotalFound = LocationRowViewModel.FormatSize(runningTotal);
        });

        try
        {
            // Captured before saving this scan, or the comparison would be
            // against itself.
            var history = await HistoryAsync();
            var previous = history is null
                ? null
                : await Task.Run(() => history.GetLatestAsync(_cts.Token));

            // Off the window's thread: a scanner that does work before its first await would
            // otherwise freeze the window and hold every streamed row until the end.
            var ct = _cts.Token;
            var results = await Task.Run(() => _scanner.ScanAsync(new Throttled(progress), ct));
            _lastResults = results;

            // Rebuild from the returned results rather than trusting what the
            // progress callback happened to deliver. Progress<T> marshals
            // asynchronously, so reports can arrive late or not at all, and the
            // final list must be correct regardless of how it got filled.
            Rows.Clear();

            long total = 0;
            foreach (var result in results.Where(r => r.Exists && r.SizeBytes >= MinimumRowBytes))
            {
                var location = Locations.FirstOrDefault(l => l.Id == result.LocationId);
                if (location is null) continue;

                Rows.Add(new LocationRowViewModel(result, location, _lastAccess, neverTouch));
                total += result.SizeBytes;
            }

            TotalFound = LocationRowViewModel.FormatSize(total);
            ApplySort();

            HasScanned = true;
            ExportCommand.NotifyCanExecuteChanged();
            FindDuplicatesCommand.NotifyCanExecuteChanged();

            await RecordAndCompareAsync(results, previous, _cts.Token);
            await UpdateForecastAsync(_cts.Token);
            var disks = DescribeVirtualDisks(results, _cts.Token);
            BuildPlan(results, disks);

            var elapsed = (DateTime.UtcNow - started).TotalSeconds;
            StatusText = Rows.Count == 0
                ? Localizer.F("No developer or AI caches here. {0}, {1} and {2} still help free space.", Localizer.T("Windows extras"), Localizer.T("Drive map"), Localizer.T("Smart Care"))
                : Localizer.N(Rows.Count, "Found {0} location in {1:F1}s. Nothing was modified.", "Found {0} locations in {1:F1}s. Nothing was modified.", elapsed);
            // The total is a floor when some folders could not be read, said in so many words.
            var partly = results.Count(r => r.Exists && r.DeniedDirectories > 0 && r.SizeBytes >= MinimumRowBytes);
            if (partly > 0)
                StatusText += " " + Localizer.N(partly, "{0} location could not be read in full, so the real total is a little larger.", "{0} locations could not be read in full, so the real total is a little larger.");
        }
        catch (OperationCanceledException)
        {
            StatusText = Localizer.T("Scan cancelled.");
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private async Task RecordAndCompareAsync(
        IReadOnlyList<ScanResult> results, Snapshot? previous, CancellationToken ct)
    {
        if (await HistoryAsync() is not { } history) return;

        try
        {
            await history.SaveAsync(
                results, DateTime.UtcNow,
                new DriveCapacityReader().ForPath(AppDomain.CurrentDomain.BaseDirectory), ct);

            if (previous is null)
            {
                ChangeSummary = Localizer.T("First scan recorded. Scan again later to see what changed.");
                HasChanges = true;
                return;
            }

            var current = await history.GetLatestAsync(ct);
            if (current is null) return;

            var delta = SnapshotDiffer.Compare(previous, current);
            var changed = delta.Changed.ToList();

            foreach (var location in changed)
                Changes.Add(new DeltaRowViewModel(location));

            var newlyTracked = delta.NewlyTracked.ToList();

            ChangeSummary = changed.Count == 0
                ? Localizer.F("Nothing changed since {0}.", DescribeAge(DateTime.UtcNow - delta.FromUtc))
                : Localizer.F("Since {0}: {1}", DescribeAge(DateTime.UtcNow - delta.FromUtc), Signed(delta.TotalDeltaBytes));

            // Said separately, and never counted as growth: this data may have
            // been on disk for months, we simply were not looking at it before.
            if (newlyTracked.Count > 0)
            {
                var size = LocationRowViewModel.FormatSize(newlyTracked.Sum(l => l.CurrentBytes));
                ChangeSummary += "  " + Localizer.N(newlyTracked.Count,
                    "Now tracking {0} new location ({1}); how long that data has been there is unknown.",
                    "Now tracking {0} new locations ({1}); how long that data has been there is unknown.", size);
            }

            HasChanges = true;
        }
        catch (Exception ex)
        {
            // History is a bonus, not the product. Failing to write it is not a
            // reason to fail the scan the user actually asked for.
            AppLog.Warn($"Could not record scan history: {ex.Message}");
        }
    }

    /// <summary>
    /// Project artifacts need a root from the user: scanning every drive for
    /// node_modules would be slow and would wander into folders that are none of
    /// the app's business.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanProjectsAsync()
    {
        var root = _folderPicker.PickFolder(Localizer.T("Choose your projects folder"));
        if (string.IsNullOrWhiteSpace(root)) return;
        RememberProjectsFolder(root);
        await ScanProjectsInAsync(root);
    }

    /// <summary>Where the chosen projects folder is remembered, so Smart Scan includes it; replaceable for tests.</summary>
    public string ProjectsFolderPath { get; init; } = Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "projects-folder.txt");

    private void RememberProjectsFolder(string root)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ProjectsFolderPath)!);
            File.WriteAllText(ProjectsFolderPath, root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The projects folder chosen before, if it is still there.</summary>
    private string? RememberedProjectsFolder()
    {
        try
        {
            if (!File.Exists(ProjectsFolderPath)) return null;
            var root = DevStorage.Core.OwnDataFile.ReadText(ProjectsFolderPath).Trim();
            return root.Length > 0 && Directory.Exists(root) ? root : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private async Task ScanProjectsInAsync(string root)
    {
        IsScanning = true;
        Projects.Clear();
        HasProjects = false;

        _cts = new CancellationTokenSource();

        try
        {
            StatusText = Localizer.F("Scanning projects under {0}...", root);

            var artifacts = await _projectScanner.ScanAsync(root, null, _cts.Token);

            foreach (var artifact in artifacts)
                Projects.Add(new ProjectRowViewModel(artifact));
            RefreshIdleProjectsClear();
            BuildCare();

            var total = artifacts.Sum(a => a.SizeBytes);
            ProjectsSummary = artifacts.Count == 0
                ? Localizer.F("No build or dependency directories under {0}.", root)
                : $"{artifacts.Count} artifacts under {root} — {LocationRowViewModel.FormatSize(total)}";

            var idle = Projects.Where(p => p.IsIdleProject).ToList();
            if (idle.Count > 0)
                ProjectsSummary += "    " + Localizer.F("{0} of it is in projects not changed for 6 months or more.",
                    LocationRowViewModel.FormatSize(artifacts.Where(a => idle.Any(i => i.ArtifactPath == a.ArtifactPath)).Sum(a => a.SizeBytes)));

            // How much of that is the same package installed repeatedly, which
            // is the part with an action attached rather than just a number.
            if (artifacts.Count > 0)
            {
                var node = await new NodeModulesAnalyzer().AnalyseAsync(artifacts, null, _cts.Token);
                var python = await new PythonEnvironmentAnalyzer().AnalyseAsync(artifacts, null, _cts.Token);

                var duplicated = node.RecoverableBytes + python.RecoverableBytes;

                if (duplicated > 0)
                {
                    ProjectsSummary +=
                        $"    {LocationRowViewModel.FormatSize(duplicated)} of that is the same " +
                        "packages installed more than once.";
                }
            }

            // Cached NuGet versions no project here uses. Said only when .NET
            // projects were found: with none, "used by none of them" is true of
            // every package and would read as advice to remove them all.
            var nuget = await NuGetReachability.AnalyseAsync([root], NuGetPackagesFolder, _cts.Token);
            if (nuget.ProjectsFound > 0 && nuget.Unused.Count > 0)
            {
                ProjectsSummary += "    " + Localizer.F("NuGet: {0} cached package versions ({1}) are not used by any of the {2} .NET projects here (projects elsewhere are not counted). To plan removing them: {3}",
                    nuget.Unused.Count, LocationRowViewModel.FormatSize(nuget.UnusedBytes), nuget.ProjectsFound,
                    $"sparewise plan --free {nuget.UnusedBytes} --only nuget-packages --nuget-projects \"{root}\"");
            }

            HasProjects = true;
            StatusText = Localizer.T("Project scan complete. Nothing was modified.");
        }
        catch (OperationCanceledException)
        {
            StatusText = Localizer.T("Project scan cancelled.");
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>
    /// Found bytes mean nothing without the drive they sit on. This is the frame
    /// of reference every competitor leads with and the app previously lacked.
    /// </summary>
    private static string DescribeDrives()
    {
        try
        {
            var drives = new DriveCapacityReader().GetFixedDrives();

            return string.Join("    ", drives.Select(d =>
                Localizer.F("{0} {1} free of {2} ({3} full)", d.Name, LocationRowViewModel.FormatSize(d.FreeBytes),
                    LocationRowViewModel.FormatSize(d.TotalBytes), d.UsedPercentText)));
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Writes the scan to a file. The report repeats the caveats the UI shows,
    /// because a number pasted into a ticket outlives the screen it came from.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private void Export()
    {
        var path = _fileSaver.PickSavePath(
            $"sparewise-{DateTime.Now:yyyy-MM-dd}.md");

        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var format = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                ? ReportFormat.Csv
                : ReportFormat.Markdown;

            var report = ReportExporter.Export(
                _lastResults, new DriveCapacityReader().GetFixedDrives(),
                _lastAccess, DateTime.UtcNow, format);

            File.WriteAllText(path, report, ReportExporter.FileEncoding);
            StatusText = Localizer.F("Report saved to {0}", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Report export failed", ex);
            StatusText = Localizer.T("Could not write the report to that location.");
        }
    }

    public bool CanExport => _lastResults.Count > 0 && !IsScanning;

    /// <summary>
    /// Looks for the same model held by two different AI tools.
    ///
    /// Scoped to the AI model locations rather than everything scanned: that is
    /// where the case actually occurs, and those directories hold a handful of
    /// very large files, so the search is quick. Running it across the package
    /// caches would enumerate hundreds of thousands of files to find almost
    /// nothing, since the finder ignores anything under 32 MB.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task FindDuplicatesAsync()
    {
        var roots = _lastResults
            .Where(r => r.Exists && r.Category == ArtifactCategory.AiModels)
            .Select(r => r.ResolvedPath)
            .ToList();

        if (roots.Count == 0)
        {
            // After a scan with no AI model folders there is nothing to compare; before one, a scan is needed.
            DuplicatesSummary = _lastResults.Count > 0
                ? Localizer.T("No AI model folders on this PC, so there are no copies to compare.")
                : Localizer.T("Scan first, then this looks for the same model held by two tools.");
            HasDuplicates = true;
            return;
        }

        IsScanning = true;
        Duplicates.Clear();
        _cts = new CancellationTokenSource();

        try
        {
            StatusText = Localizer.T("Comparing AI model files...");

            var sets = await new DuplicateFinder().FindAsync(roots, null, _cts.Token);
            var recoverable = sets.Sum(s => s.RecoverableBytes);

            foreach (var set in sets.Take(20))
            {
                Duplicates.Add(
                    $"{LocationRowViewModel.FormatSize(set.RecoverableBytes)} recoverable — " +
                    $"{set.Paths.Count} copies of {Path.GetFileName(set.Paths[0])}");
            }

            DuplicatesSummary = sets.Count == 0
                ? Localizer.T("No duplicated model files found across your AI tools.")
                : $"{sets.Count} duplicated files — " +
                  $"{LocationRowViewModel.FormatSize(recoverable)} recoverable by keeping one copy each";

            HasDuplicates = true;
            StatusText = Localizer.T("Comparison complete. Nothing was modified.");
        }
        catch (OperationCanceledException)
        {
            StatusText = Localizer.T("Comparison cancelled.");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Duplicate search failed: {ex.Message}");
            StatusText = Localizer.T("Could not compare the model files.");
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>Returns the disks found, so the plan can rank them too.</summary>
    private IReadOnlyList<VirtualDisk> DescribeVirtualDisks(
        IReadOnlyList<ScanResult> results, CancellationToken ct)
    {
        VirtualDisks.Clear();

        try
        {
            var roots = results
                .Where(r => r.Exists && r.Category == ArtifactCategory.Containers)
                .Select(r => r.ResolvedPath)
                .ToList();

            var found = VirtualDiskAdvisor.Find(roots, ct);

            foreach (var disk in found)
            {
                var advice = VirtualDiskAdvisor.Advise(disk);

                VirtualDisks.Add(
                    $"{LocationRowViewModel.FormatSize(disk.OnDiskBytes)}  " +
                    $"{(disk.IsSparse ? "sparse" : "not sparse")}  {disk.Path}");

                VirtualDisks.Add($"    {advice.Explanation}");

                foreach (var step in advice.Steps) VirtualDisks.Add($"    $ {step}");
            }

            HasVirtualDisks = VirtualDisks.Count > 0;
            return found;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Virtual disk check failed: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// The ranked plan. This is the answer to the question someone actually
    /// arrived with, so it sits above the raw findings rather than below them.
    /// </summary>
    private void BuildPlan(IReadOnlyList<ScanResult> results, IReadOnlyList<VirtualDisk> disks)
    {
        Actions.Clear();

        try
        {
            var plan = ActionPlanner.Plan(results, Locations, disks, say: Localizer.F);

            foreach (var action in plan.Take(6)) Actions.Add(new ActionRowViewModel(action));

            // Only measured, reversible figures are summed. Estimates and
            // unknowns are shown on their own rows but never folded into a
            // headline nobody could stand behind.
            var certain = plan
                .Where(a => a.Certainty == Certainty.Measured && a.RecoverableBytes is not null)
                .Sum(a => a.RecoverableBytes!.Value);

            ActionsSummary = Actions.Count == 0
                ? Localizer.T("Nothing here is worth clearing.")
                : Localizer.F("{0} is measured and rebuilds by itself.", LocationRowViewModel.FormatSize(certain));

            HasActions = Actions.Count > 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not build the plan: {ex.Message}");
        }
    }

    private async Task UpdateForecastAsync(CancellationToken ct)
    {
        if (await HistoryAsync() is not { } history) return;

        try
        {
            var all = await history.GetAllAsync(ct);
            var estimate = FillForecast.Estimate(all, DateTime.UtcNow);
            if (estimate is null) return; // not enough history yet, which is normal
            _fillCause = FillCause.Explain(all, DateTime.UtcNow);

            // In days, like Home's drive card, so the two never disagree; translated like every other line.
            ForecastText = Localizer.F("At this pace the drive is full in about {0} days, based on {1} scans over {2} days.",
                (int)Math.Ceiling(estimate.DaysUntilFull), estimate.SnapshotsUsed, (int)Math.Round(estimate.ObservedDays));

            HasForecast = true;
            _daysUntilFull = (int)Math.Ceiling(estimate.DaysUntilFull);
            RefreshHome();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Forecast failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Removes the rows the user ticked, and nothing else.
    ///
    /// Only caches that rebuild by themselves can be ticked at all, nothing is
    /// ticked by default, the exact amount and file count are stated before
    /// anything happens, and the engine re-checks every path against the safety
    /// rules as it goes rather than trusting this list.
    /// </summary>
    /// <summary>One row's own button: the same confirmation and engine as Delete selected, for that row only.</summary>
    [RelayCommand]
    private async Task DeleteRowAsync(LocationRowViewModel? row)
    {
        if (row is null || !row.CanDelete || IsScanning) return;
        foreach (var r in Rows) r.IsSelected = ReferenceEquals(r, row);
        await DeleteSelectedAsync();
    }

    /// <summary>Why the Recycle Bin could not take what failed, in the reader's language, with what to change.</summary>
    private static string BinRefusals(DevStorage.Core.Engine.ApplyOutcome outcome)
    {
        var lines = outcome.Steps
            .Where(s => s.Status == DevStorage.Core.Engine.StepStatus.Failed)
            .Select(s => (s.Step.Name, Refusal: DevStorage.Core.Cleanup.RecycleBinGuard.Check(s.Step.Path, s.Step.Bytes)))
            .Where(x => x.Refusal is not null)
            .Select(x => x.Refusal!.Kind switch
            {
                DevStorage.Core.Cleanup.BinRefusalKind.TooLarge => Localizer.F("{0} ({1}) is larger than the Recycle Bin can hold on {2} ({3}), so it stayed. To clear it, set the bin's maximum to at least {4}: right-click the Recycle Bin on the desktop, Properties, Custom size.",
                    x.Name, LocationRowViewModel.FormatSize(x.Refusal.ItemBytes), x.Refusal.Drive,
                    LocationRowViewModel.FormatSize(x.Refusal.MaxBytes ?? 0),
                    LocationRowViewModel.FormatSize(DevStorage.Core.Cleanup.RecycleBinGuard.NeededBytes(x.Refusal.ItemBytes))),
                DevStorage.Core.Cleanup.BinRefusalKind.TurnedOff => Localizer.F("The Recycle Bin is turned off for {0}, so {1} stayed: Sparewise never deletes permanently. Turn the bin back on in its Properties to clear it.",
                    x.Refusal.Drive, x.Name),
                _ => Localizer.F("{0} has no Recycle Bin, so {1} stayed: Sparewise never deletes permanently.", x.Refusal.Drive, x.Name)
            })
            .Distinct()
            .ToList();
        return lines.Count == 0 ? "" : " " + string.Join(" ", lines);
    }

    /// <summary>Said when Windows reports a metered connection: downloading the caches again would use the data plan.</summary>
    public Func<bool> IsMeteredConnection { get; init; } = DevStorage.Core.Diagnostics.MeteredConnection.IsMetered;

    /// <summary>
    /// What clearing these costs in downloads: package caches and models come back from the internet,
    /// build output and shader caches are made again on this PC. The metered note only when something downloads.
    /// </summary>
    private string RedownloadNote(IEnumerable<LocationRowViewModel> rows)
    {
        var atMost = DevStorage.Core.Advice.Redownload.AtMostBytes(rows.Select(r => (r.LocationId, r.CategoryKind, r.SizeBytes)));
        return atMost == 0
            ? Localizer.T("All of this is made again on this PC by its own tool; nothing needs downloading.")
            : Localizer.F("Each of these is rebuilt by its own tool the next time it runs. At most {0} would be downloaded again, and only what your tools actually need.", LocationRowViewModel.FormatSize(atMost)) +
              MeteredNote();
    }

    private string MeteredNote() => IsMeteredConnection()
        ? " " + Localizer.T("This PC is on a metered connection now, so downloading them again would use your data plan. You may prefer to wait for an unlimited connection.")
        : "";

    /// <summary>Asked before clearing: which program that uses these caches is open now. Replaceable for tests.</summary>
    public Func<IEnumerable<string>, IReadOnlyList<string>> AppsUsing { get; init; } = DevStorage.Core.Cleanup.RunningApps.Using;

    private string RunningNote(IEnumerable<string> locationIds) => AppsUsing(locationIds) is { Count: > 0 } apps
        ? "\n\n" + Localizer.F("{0} is open now. Close it first for a full clean: files it has open stay where they are.", string.Join(", ", apps))
        : "";

    /// <summary>Names the programs holding files open (Windows' Restart Manager). Replaceable for tests.</summary>
    public Func<IEnumerable<string>, IReadOnlyList<string>> ProgramsHolding { get; init; } = DevStorage.Core.Cleanup.InUseBy.Programs;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task DeleteSelectedAsync()
    {
        var selected = Rows.Where(r => r.IsSelected && r.CanDelete).ToList();

        AppLog.Info(
            $"Delete requested: {Rows.Count} rows, {Rows.Count(r => r.IsSelected)} ticked, " +
            $"{selected.Count} eligible");

        if (selected.Count == 0)
        {
            // Pressing the button with nothing ticked used to do nothing at all,
            // which looks exactly like a broken button.
            StatusText = Localizer.T("Tick one or more caches first. Only caches that rebuild by themselves can be ticked.");
            return;
        }

        var total = LocationRowViewModel.FormatSize(selected.Sum(r => r.SizeBytes));

        // Who pays for clearing each cache, when projects have been scanned.
        var projectFolders = Projects.Select(p => p.ProjectPath).Distinct().ToList();
        var affected = selected
            .Select(r => DevStorage.Core.Advice.Consequences.Describe(r.LocationId, r.DisplayName, projectFolders))
            .OfType<string>()
            .ToList();

        var confirmed = _confirmation.Confirm(
            Localizer.T("Move selected caches to the Recycle Bin"),
            Localizer.F("Move {0} from {1} location(s) to the Recycle Bin?", total, selected.Count) + "\n\n" +
            ConfirmList(selected.Select(r => $"  {r.Size}  {r.DisplayName}")) +
            (affected.Count > 0 ? "\n\n" + string.Join("\n", affected) : "") +
            "\n\n" + Localizer.T("None of this is one of your own files: it all rebuilds by itself, and nothing that exists only here is touched.") +
            "\n\n" + RedownloadNote(selected) +
            RunningNote(selected.Select(r => r.LocationId)) +
            " " + Localizer.T("They go to the Recycle Bin. Nothing is deleted permanently: if the bin cannot take something (too large, or a file in use), the rest stays where it is.") +
            "\n\n" + Localizer.T("The disk space comes back when the Recycle Bin is emptied.") +
            BinOverflowNote(selected.Select(r => (r.ResolvedPath, r.SizeBytes))));

        if (!confirmed) return;
        await RecycleCachesAsync(selected);
    }

    /// <summary>
    /// Set aside instead of the Recycle Bin: the caches move into the undo area on the same drive, where the
    /// bin's size limit does not apply, and Free space now > Set aside puts them back in one click until they
    /// are released (14 days, or the organization's setting).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task SetAsideSelectedAsync()
    {
        var selected = Rows.Where(r => r.IsSelected && r.CanDelete).ToList();
        if (selected.Count == 0)
        {
            StatusText = Localizer.T("Tick one or more caches first. Only caches that rebuild by themselves can be ticked.");
            return;
        }
        // Setting aside is a rename on the item's own drive; removable and network drives cannot keep set-aside
        // items, so caches there are left out here and named, instead of failing later as "could not be removed".
        var elsewhere = selected.Where(r => !DevStorage.Core.Cleanup.UndoWindow.CanHoldFrom(r.ResolvedPath, DevStorage.Core.Cleanup.UndoWindow.DefaultRoot)).ToList();
        selected = selected.Except(elsewhere).ToList();
        var otherDrives = elsewhere.Count == 0 ? "" : "\n\n" + Localizer.F("Left out: {0} is on a removable or network drive, where nothing can be set aside. Use Move to Recycle Bin for it.",
            string.Join(", ", elsewhere.Select(r => r.DisplayName)));
        if (selected.Count == 0)
        {
            StatusText = otherDrives.Trim();
            return;
        }
        var total = LocationRowViewModel.FormatSize(selected.Sum(r => r.SizeBytes));
        var days = (int)Math.Round(DevStorage.Core.Cleanup.UndoWindow.Retention.TotalDays);
        if (!_confirmation.Confirm(Localizer.T("Set aside the selected caches"),
                Localizer.F("Set aside {0} from {1} location(s)?", total, selected.Count) + "\n\n" +
                ConfirmList(selected.Select(r => $"  {r.Size}  {r.DisplayName}")) + "\n\n" +
                Localizer.F("They are set aside on the same drive: put them back for {0} days from Free space now > Set aside. Their space comes back once they reach the Recycle Bin and it is emptied: after those days, or sooner with Move to the Recycle Bin now.", days) +
                "\n\n" + RedownloadNote(selected) +
                RunningNote(selected.Select(r => r.LocationId)) +
                "\n\n" + Localizer.T("The space comes back when they are released.") + otherDrives))
            return;
        await RecycleCachesAsync(selected, DevStorage.Core.Engine.ActionKind.Hold);
    }

    /// <summary>
    /// Moves caches the person already agreed to (here or in Smart Care) to the Recycle Bin, or sets them
    /// aside, through the engine, which checks every step against the safety rules again; then scans again.
    /// </summary>
    private async Task<DevStorage.Core.Engine.ApplyOutcome?> RecycleCachesAsync(List<LocationRowViewModel> selected,
        DevStorage.Core.Engine.ActionKind action = DevStorage.Core.Engine.ActionKind.Recycle)
    {
        var setAside = action == DevStorage.Core.Engine.ActionKind.Hold;
        DevStorage.Core.Engine.ApplyOutcome? result = null;
        IsScanning = true;
        _cts = new CancellationTokenSource();

        try
        {
            StatusText = setAside ? Localizer.T("Setting aside...") : Localizer.T("Moving to the Recycle Bin...");

            // Through the engine like every other change: the plan is re-verified
            // step by step against the safety rules and recorded in the audit log.
            var now = DateTime.UtcNow;
            var plan = new DevStorage.Core.Engine.Plan
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedUtc = now,
                ExpiresUtc = now + DevStorage.Core.Engine.Planner.PlanLifetime,
                TargetBytes = 0,
                Steps = selected.Select(r => new DevStorage.Core.Engine.PlanStep
                {
                    ItemId = r.LocationId,
                    Name = r.DisplayName,
                    Path = r.ResolvedPath,
                    Bytes = r.SizeBytes,
                    Action = action,
                    Reason = r.DeleteReason
                }).ToList()
            };

            var outcome = await Task.Run(() => CreateExecutor().Apply(
                plan, PersonsPolicy(), confirmedByPerson: true), _cts.Token);
            result = outcome;

            var moved = outcome.Steps.Count(s => s.Status == DevStorage.Core.Engine.StepStatus.Done);
            var failed = outcome.Steps.Count - moved;
            var inUse = outcome.Steps.Sum(s => s.LeftInUse);

            // Which programs hold what stayed behind, asked of Windows (Restart Manager), so the message can name them.
            var holdingSteps = outcome.Steps.Where(s => s.LeftInUse > 0).ToList();
            var holders = holdingSteps.Count == 0 ? [] :
                await Task.Run(() => ProgramsHolding(holdingSteps.SelectMany(s => DevStorage.Core.Cleanup.InUseBy.FilesLeftIn(s.Step.Path))));
            var heldIn = string.Join(", ", holdingSteps.Select(s => s.Step.Name).Distinct());

            // Space in the Recycle Bin is still used space, so this says "moved",
            // not "freed": claiming freed space that is still on the disk would be
            // exactly the kind of inaccuracy this tool exists to avoid.
            StatusText =
                (setAside
                    ? Localizer.F("Set aside {0} from {1} location(s). Put back any time from Free space now > Set aside.", LocationRowViewModel.FormatSize(outcome.RemovedBytes), moved)
                    : Localizer.F("Moved {0} from {1} location(s) to the Recycle Bin.", LocationRowViewModel.FormatSize(outcome.RemovedBytes), moved)) +
                (failed > 0 ? " " + Localizer.F("{0} could not be removed.", failed) + BinRefusals(outcome) : "") +
                (inUse > 0 && holders.Count > 0
                    ? " " + Localizer.F("{0} has files open in {1}, so those stayed. Close it and move them again to clear them.", string.Join(", ", holders), heldIn)
                    : inUse > 0 ? " " + Localizer.N(inUse, "{0} file in use was left; close the program using it and delete again to clear it.",
                        "{0} files in use were left; close the program using them and delete again to clear them.") : "") +
                " " + (setAside ? Localizer.T("The space comes back when they are released.") : Localizer.T("The space comes back when the bin is emptied."));

            // Nothing moved: say why, instead of a status line the rescan overwrites at once. Found on a
            // second PC: new Teams keeps running in the notification area, holds its cache, and the row
            // button looked as if it did nothing.
            if (outcome.RemovedBytes == 0)
            {
                var held = outcome.Steps.Where(s => s.LeftInUse > 0).Select(s => s.Step.Name).Distinct().ToList();
                StatusText = held.Count > 0 && holders.Count > 0
                    ? Localizer.F("{0} has {1} open, so nothing was moved. Close {0} and try again.", string.Join(", ", holders), string.Join(", ", held)) +
                      " " + Localizer.T("Some programs, such as Teams, keep running by the clock after their window is closed: quit them there too.")
                    : held.Count > 0
                    ? Localizer.F("{0}: in use by an open program, so nothing was moved. Close it and try again.", string.Join(", ", held)) +
                      " " + Localizer.T("Some programs, such as Teams, keep running by the clock after their window is closed: quit them there too.")
                    : Localizer.F("{0} could not be removed.", outcome.Steps.Count);
            }

            foreach (var row in selected) row.IsSelected = false;

            // The status line is rewritten by the rescan below, so the result
            // also goes on a card that stays until the person dismisses it.
            // The drive bar shows what emptying the bin gives back; set-aside items say they can be put back.
            ShowResult(StatusText, setAside ? 0 : outcome.Steps.Where(s => s.Step.Action == DevStorage.Core.Engine.ActionKind.Recycle).Sum(s => s.RemovedBytes), setAside);

            // Re-scan so the figures reflect what is actually there now rather
            // than what was there before the deletion.
            await ScanAsync();
        }
        catch (OperationCanceledException)
        {
            StatusText = Localizer.T("Stopped. Anything already moved is in the Recycle Bin.");
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
        return result;
    }

    /// <summary>
    /// The verdict for a path at the moment of deletion, looked up from the
    /// location table rather than carried along from the UI.
    /// </summary>
    private CleanupVerdict VerdictFor(string path)
    {
        var result = _lastResults.FirstOrDefault(r =>
            string.Equals(r.ResolvedPath, path, StringComparison.OrdinalIgnoreCase));

        var location = result is null
            ? null
            : Locations.FirstOrDefault(l => l.Id == result.LocationId);

        return location is null
            ? new CleanupVerdict
            {
                Eligibility = CleanupEligibility.Refused,
                Reason = "That path is not one this scan found."
            }
            : CleanupSafety.Evaluate(location, path);
    }

    /// <summary>Stops the operation in progress; during a Smart Scan, the whole Smart Scan (the steps still to come are skipped).</summary>
    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
        _smartCts?.Cancel();
    }

    [RelayCommand]
    private void CopyText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        // The app only ever puts a command on the clipboard. It never runs one.
        _clipboard.SetText(text);
    }

    private static string Signed(long bytes) => bytes switch
    {
        > 0 => "+" + LocationRowViewModel.FormatSize(bytes),
        < 0 => "-" + LocationRowViewModel.FormatSize(-bytes),
        _ => Localizer.T("no net change")
    };

    private static string DescribeAge(TimeSpan since) => since.TotalDays switch
    {
        < 1 when since.TotalHours < 1 => Localizer.T("the last scan"),
        < 1 => Localizer.N((int)since.TotalHours, "{0} hour ago", "{0} hours ago"),
        < 2 => Localizer.T("yesterday"),
        < 30 => Localizer.F("{0} days ago", (int)since.TotalDays),
        < 365 => Localizer.N((int)(since.TotalDays / 30), "{0} month ago", "{0} months ago"),
        _ => Localizer.N((int)(since.TotalDays / 365), "{0} year ago", "{0} years ago")
    };
}

/// <summary>
/// Passes on every finished result, but "now scanning ..." reports at most ten times a second.
/// A scanner reports per item, and posting each one to the window's thread kept it so busy
/// that the window stopped answering while it scanned.
/// </summary>
internal sealed class Throttled(IProgress<DevStorage.Core.Models.ScanProgress> inner) : IProgress<DevStorage.Core.Models.ScanProgress>
{
    private long _lastTicks;

    public void Report(DevStorage.Core.Models.ScanProgress value)
    {
        var now = Environment.TickCount64;
        if (value.Result is null && now - Interlocked.Read(ref _lastTicks) < 100) return;
        Interlocked.Exchange(ref _lastTicks, now);
        inner.Report(value);
    }
}
