using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.History;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>One line of a report: a size, what it is, a plain detail and, where there is one, the owning tool's command.</summary>
public sealed record ReportRowViewModel(string Size, string Title, string Detail, string? Command, double Bar)
{
    public bool HasDetail => Detail.Length > 0;
    public bool HasCommand => !string.IsNullOrEmpty(Command);
    public bool HasSize => Size.Length > 0;

    /// <summary>The model's own folder, for a Remove that moves it to the Recycle Bin; null when only its tool can remove it.</summary>
    public string? RemovePath { get; init; }
    public long Bytes { get; init; }
    public bool HasRemove => RemovePath is not null;

    /// <summary>The folder to remove is an editor extension leftover rather than an AI model.</summary>
    public bool RemovesExtension { get; init; }

    /// <summary>The row is an editor's state-database backup copy (to the Recycle Bin).</summary>
    public bool RemovesEditorBackup { get; init; }

    /// <summary>The row is a Visual Studio component cache (to the Recycle Bin).</summary>
    public bool RemovesVsCache { get; init; }

    /// <summary>The row is an editor workspace folder for a project that is gone (to the Recycle Bin).</summary>
    public bool RemovesWorkspace { get; init; }

    /// <summary>A model file another tool keeps byte for byte: "Store once" makes it a hard link to that copy.</summary>
    public ModelCopy? ShareCopy { get; init; }
    public bool HasShare => ShareCopy is not null;

    /// <summary>A package cache whose unused part can be set aside on its own ("Clear unused part").</summary>
    public CacheAge? UnusedPart { get; init; }
    public bool HasClearUnused => UnusedPart is not null;

    /// <summary>A Hugging Face model folder with older revisions that can be set aside on their own.</summary>
    public string? OldVersionsRepo { get; init; }
    public bool HasOldVersions => OldVersionsRepo is not null;

    /// <summary>A hibernated project's archive that can be restored where the project was.</summary>
    public string? RestoreArchive { get; init; }
    public bool HasRestore => RestoreArchive is not null;

    /// <summary>An idle project (or whole repository) that can be hibernated from the card.</summary>
    public string? HibernatePath { get; init; }

    /// <summary>A developer process left running after what started it closed, which the person may end.</summary>
    public LeftRunning? EndProcess { get; init; }
    public bool HasEndProcess => EndProcess is not null;
    public bool HasHibernate => HibernatePath is not null;
    public override string ToString() => $"{Size} {Title}. {Detail}";
}

/// <summary>One report card: a heading, an optional note under it, and its rows.</summary>
public sealed record ReportSectionViewModel(string Heading, string Note, IReadOnlyList<ReportRowViewModel> Rows)
{
    public bool HasNote => Note.Length > 0;

    /// <summary>The line under the report's name in the list: how many items, and their total size when they have one.</summary>
    public string Summary
    {
        get
        {
            // No rows: the note's first sentence ("Docker is not running."), so no report shows a blank line.
            if (Rows.Count == 0) return HasNote ? FirstSentence(Note) : Localizer.T("Nothing found");
            var count = Localizer.N(Rows.Count, "{0} item", "{0} items");
            var bytes = Rows.Sum(r => r.Bytes);
            return bytes > 0 ? count + " · " + LocationRowViewModel.FormatSize(bytes) : count;
        }
    }
    public override string ToString() => Heading;

    private static string FirstSentence(string text)
    {
        foreach (var end in new[] { ". ", "。", "। ", "۔ " })
            if (text.IndexOf(end, StringComparison.Ordinal) is var i and > 0) return text[..(i + end.TrimEnd().Length)];
        return text;
    }
}

/// <summary>
/// Read-only reports in the window: local models one by one, large downloads
/// and where they came from, what grew recently, and Docker's own view.
/// Nothing here changes the disk; each item shows the owning tool's command.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Folders the reports read; replaceable for tests so they never read the owner's data.</summary>
    public string? OllamaModelsFolder { get; init; }
    public string? HuggingFaceHubFolder { get; init; }
    public IReadOnlyList<string>? LmStudioModelsFolders { get; init; }
    public string? DownloadsFolder { get; init; }
    public IReadOnlyList<string>? MediaFolders { get; init; }
    public bool IncludeDocker { get; init; } = true;

    [ObservableProperty]
    private string _reportsText = "";

    [ObservableProperty]
    private bool _showReports;

    /// <summary>After a run with nothing to show, the plain sentence saying so is shown instead of cards.</summary>
    public bool HasNoReportCards => ShowReports && !IsBuildingReports && ReportSections.Count == 0;

    /// <summary>The same reports as cards and rows; ReportsText stays as their plain-text form.</summary>
    public System.Collections.ObjectModel.ObservableCollection<ReportSectionViewModel> ReportSections { get; } = [];

    /// <summary>The report shown on the right; the list on the left picks it. A report replaced in place (a row
    /// removed) stays chosen, and the first report is chosen when the list fills.</summary>
    [ObservableProperty] private ReportSectionViewModel? _selectedReportSection;

    private void FollowReportSelection(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Replace && ReferenceEquals(e.OldItems?[0], SelectedReportSection))
            SelectedReportSection = (ReportSectionViewModel?)e.NewItems?[0];
        else if (SelectedReportSection is null || !ReportSections.Contains(SelectedReportSection))
            SelectedReportSection = ReportSections.FirstOrDefault();
    }

    /// <summary>Puts a report row's command on the clipboard. Running it is the person's choice, in their own terminal.</summary>
    [RelayCommand]
    private void CopyReportCommand(string? command)
    {
        if (string.IsNullOrEmpty(command)) return;
        _clipboard.SetText(command);
        StatusText = Localizer.F("Copied: {0}", command);
    }

    /// <summary>Where removed models go. Replaceable for tests.</summary>
    public DevStorage.Core.Cleanup.IRecycler ModelRecycler { get; init; } = new DevStorage.Core.Cleanup.Recycler();

    /// <summary>
    /// Moves one model's own folder to the Recycle Bin after one plain confirmation. Only Hugging Face and LM Studio
    /// models offer this: each has a folder of its own. Through the engine, which checks the folder again.
    /// </summary>
    [RelayCommand]
    private async Task RemoveModelAsync(ReportRowViewModel? row)
    {
        if (row?.RemovePath is not { } folder) return;
        var confirmed = row.RemovesWorkspace
            ? _confirmation.Confirm(
                Localizer.T("Remove the editor's folder for a deleted project"),
                Localizer.F("Move {0} ({1}) to the Recycle Bin?", row.Title, row.Size) + "\n\n" +
                Localizer.T("The project folder it belonged to no longer exists. If you open that project again, the editor starts a new one.") + " " +
                Localizer.T("It goes to the Recycle Bin, so you can put it back. The space comes back when the bin is emptied."))
            : row.RemovesVsCache
            ? _confirmation.Confirm(
                Localizer.T("Remove Visual Studio's component cache"),
                Localizer.F("Move {0} ({1}) to the Recycle Bin?", row.Title, row.Size) + "\n\n" +
                Localizer.T("Close Visual Studio first. It makes this cache again when it starts, which makes that start a little slower; your settings and extensions stay.") + " " +
                Localizer.T("It goes to the Recycle Bin, so you can put it back. The space comes back when the bin is emptied."))
            : row.RemovesEditorBackup
            ? _confirmation.Confirm(
                Localizer.T("Remove the backup copy"),
                Localizer.F("Move {0} ({1}) to the Recycle Bin?", row.Title, row.Size) + "\n\n" +
                Localizer.T("This is the editor's second copy of its database, kept in case the first is damaged. The database itself, with your chats and settings, stays. Close the editor first; it makes a new copy when it needs one.") + " " +
                Localizer.T("It goes to the Recycle Bin, so you can put it back. The space comes back when the bin is emptied."))
            : row.RemovesExtension
            ? _confirmation.Confirm(
                Localizer.T("Remove unused extension folder"),
                Localizer.F("Move {0} ({1}) to the Recycle Bin?", row.Title, row.Size) + "\n\n" +
                Localizer.T("No profile of the editor uses this folder: it is an older version or an install that did not finish. Your installed extensions stay.") + " " +
                Localizer.T("It goes to the Recycle Bin, so you can put it back. The space comes back when the bin is emptied."))
            : _confirmation.Confirm(
            Localizer.T("Remove AI model"),
            Localizer.F("Move {0} ({1}) to the Recycle Bin?", row.Title, row.Size) + "\n\n" +
            Localizer.T("A program that uses this model downloads it again the next time it needs it.") + " " +
            Localizer.T("It goes to the Recycle Bin, so you can put it back. The space comes back when the bin is emptied.") +
            BinOverflowNote([(folder, row.Bytes)]));
        if (!confirmed) return;

        var step = row.RemovesWorkspace
            ? DevStorage.Core.Engine.Removals.WorkspaceLeftoverAt(folder, row.Bytes, row.Title)
            : row.RemovesVsCache
            ? DevStorage.Core.Engine.Removals.VisualStudioCacheAt(folder, row.Bytes, row.Title)
            : row.RemovesEditorBackup
            ? DevStorage.Core.Engine.Removals.EditorBackupAt(folder, row.Bytes, row.Title)
            : row.RemovesExtension
            ? DevStorage.Core.Engine.Removals.ExtensionLeftoverAt(folder, row.Bytes, row.Title)
            : DevStorage.Core.Engine.Removals.ModelFolderAt(folder, row.Bytes, row.Title);
        var outcome = await Task.Run(() => RemoveThroughEngine([step], ModelRecycler));
        var done = outcome.Steps.Any(s => s.Status == DevStorage.Core.Engine.StepStatus.Done);
        DevStorage.Core.Diagnostics.AppLog.Info($"Model {row.Title}: {(done ? "to the Recycle Bin" : "left")}");
        StatusText = done
            ? Localizer.F("Moved {0} to the Recycle Bin.", row.Title)
            : Localizer.F("{0} was left where it is: {1}", row.Title, outcome.Steps.FirstOrDefault()?.Detail ?? "");
        if (done)
            foreach (var section in ReportSections.ToList())
            {
                var i = ReportSections.IndexOf(section);
                ReportSections[i] = section with { Rows = section.Rows.Where(r => r != row).ToList() };
            }
    }

    /// <summary>
    /// Makes one model file a hard link to the identical file another program keeps, after one plain confirmation.
    /// Both are checked again byte for byte first; a model open in a running program is left alone.
    /// </summary>
    [RelayCommand]
    private async Task StoreModelOnceAsync(ReportRowViewModel? row)
    {
        if (row?.ShareCopy is not { } copy) return;
        var confirmed = _confirmation.Confirm(
            Localizer.T("Store once"),
            Localizer.F("{0} and {1} keep the same file ({2}). Store it once?", $"{copy.LinkTool}: {copy.LinkModel}", $"{copy.KeepTool}: {copy.KeepModel}", row.Size) + "\n\n" +
            Localizer.T("Both programs keep working. Nothing is deleted: if either program removes the model later, the other keeps it.") + " " +
            Localizer.T("Undo any time: sparewise models unshare all"));
        if (!confirmed) return;

        var problem = await Task.Run(() => ModelSharing.Share(copy, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"), ModelShareLog));
        DevStorage.Core.Diagnostics.AppLog.Info($"Store once {copy.LinkPath}: {problem ?? "done"}");
        StatusText = problem is null
            ? Localizer.F("Stored once: {0} saved.", row.Size)
            : Localizer.F("{0} was left as it is: {1}", row.Title, problem);
        if (problem is null)
            foreach (var section in ReportSections.ToList())
            {
                var i = ReportSections.IndexOf(section);
                ReportSections[i] = section with { Rows = section.Rows.Where(r => r != row).ToList() };
            }
    }

    /// <summary>
    /// Sets aside only the files of one package cache that nothing has read for 90 days, after one confirmation.
    /// What was used recently stays, so the next install does not download everything again. Undoable.
    /// </summary>
    [RelayCommand]
    private async Task ClearUnusedPartAsync(ReportRowViewModel? row)
    {
        if (row?.UnusedPart is not { } age) return;
        var confirmed = _confirmation.Confirm(
            Localizer.T("Clear unused part"),
            Localizer.F("Set aside {0} of {1}: the files nothing has read for 90 days?", row.Size, row.Title) + "\n\n" +
            Localizer.T("The files used recently stay, so the next install does not download everything again.") + " " +
            Localizer.T("They are set aside first, so you can put them back from Free space now > Set aside."));
        if (!confirmed) return;

        var undo = OpenUndoWindow();
        var (held, problem) = await Task.Run(() => CacheStaleness.ClearUnusedPart(age, undo, LastAccessTracking.Detect(), DateTime.UtcNow));
        DevStorage.Core.Diagnostics.AppLog.Info($"Clear unused part of {age.LocationId}: {(held is null ? problem : held.Bytes + " bytes")}");
        StatusText = held is not null
            ? Localizer.F("Set aside {0} from {1}. Put it back from Free space now > Set aside.", LocationRowViewModel.FormatSize(held.Bytes), row.Title)
            : Localizer.F("{0} was left as it is: {1}", row.Title, problem ?? "");
        if (held is not null)
            foreach (var section in ReportSections.ToList())
            {
                var i = ReportSections.IndexOf(section);
                ReportSections[i] = section with { Rows = section.Rows.Where(r => r != row).ToList() };
            }
    }

    /// <summary>The grows-back advice in the reader's language; each text written out so its translation is kept.</summary>
    private static string AdviceText(string advice) => advice switch
    {
        "Set a shorter retention instead: sparewise limits gradle --days 14" => Localizer.T("Set a shorter retention instead: sparewise limits gradle --days 14"),
        "Lower Docker's build cache limit instead (Docker Desktop > Settings > Resources)" => Localizer.T("Lower Docker's build cache limit instead (Docker Desktop > Settings > Resources)"),
        "npm has no size limit; clear only its unused part instead (Reports)" => Localizer.T("npm has no size limit; clear only its unused part instead (Reports)"),
        "pip has no size limit; clear only its unused part instead (Reports)" => Localizer.T("pip has no size limit; clear only its unused part instead (Reports)"),
        "Clear only its unused part instead (Reports)" => Localizer.T("Clear only its unused part instead (Reports)"),
        "Remove only unused entries instead: uv cache prune" => Localizer.T("Remove only unused entries instead: uv cache prune"),
        "Chrome keeps its cache within its own limit; clearing it again only slows browsing" => Localizer.T("Chrome keeps its cache within its own limit; clearing it again only slows browsing"),
        "Edge keeps its cache within its own limit; clearing it again only slows browsing" => Localizer.T("Edge keeps its cache within its own limit; clearing it again only slows browsing"),
        "It fills up again within a week; clearing it again frees space only for a few days" => Localizer.T("It fills up again within a week; clearing it again frees space only for a few days"),
        _ => advice
    };

    /// <summary>
    /// Sets aside only the files older revisions of a Hugging Face model use, after one confirmation. The current
    /// revision stays whole; the files wait in the undo window. Only a folder directly in the Hugging Face hub qualifies.
    /// </summary>
    [RelayCommand]
    private async Task RemoveOldVersionsAsync(ReportRowViewModel? row)
    {
        if (row?.OldVersionsRepo is not { } repo) return;
        var hub = HuggingFaceHubFolder ?? DevStorage.Core.Engine.RemovalRules.Default.HuggingFaceHub;
        if (!string.Equals(Path.GetFullPath(Path.GetDirectoryName(repo)!), Path.GetFullPath(hub), StringComparison.OrdinalIgnoreCase)) return;
        var files = await Task.Run(() => ModelInventory.OldRevisionFiles(repo));
        if (files.Count == 0) { StatusText = Localizer.F("{0} was left as it is: {1}", row.Title, Localizer.T("no older version found")); return; }
        if (!_confirmation.Confirm(Localizer.T("Remove old versions"),
                Localizer.F("Set aside the older versions of {0}? The version in use stays.", row.Title) + "\n\n" +
                Localizer.T("They are set aside first, so you can put them back from Free space now > Set aside.")))
            return;
        var held = await Task.Run(() => OpenUndoWindow().HoldFiles(repo, files, row.Title + " (old versions)"));
        StatusText = held.Held
            ? Localizer.F("Set aside {0} from {1}. Put it back from Free space now > Set aside.", LocationRowViewModel.FormatSize(held.Item!.Bytes), row.Title)
            : Localizer.F("{0} was left as it is: {1}", row.Title, held.Error ?? "");
    }

    /// <summary>Where shared model files are recorded for undo; the data folder by default. Replaceable for tests.</summary>
    public string? ModelShareLog { get; init; }

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ShowReportsAsync()
    {
        Section = AppSection.Reports;
        IsScanning = true;
        IsBuildingReports = true;
        ProgressValue = 0;
        ProgressMaximum = ReportCardCount;
        StatusText = Localizer.T("Building reports...");

        try
        {
            var usage = _lastAccess == LastAccessAvailability.Enabled ? "used" : "modified";
            var history = await HistoryAsync() is { } store ? await store.GetAllAsync() : [];

            var sections = new List<ReportSectionViewModel>();
            // Taken here, on the window's thread: the report is built in the background.
            _idleForReport = IdleProjects.Find(Projects.Select(p => p.Artifact).ToList(), 180, DateTime.UtcNow);
            _artifactsForReport = Projects.Select(p => p.Artifact).ToList();
            _nodeModulesForReport = Projects.Where(p => p.Kind == "node_modules").Select(p => p.ArtifactPath).ToList();
            _gitReposForReport = Projects.Select(p => p.ProjectPath).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => Directory.Exists(Path.Combine(p, ".git", "objects"))).ToList();
            _pythonEnvsForReport = Projects.Where(p => File.Exists(Path.Combine(p.ArtifactPath, "pyvenv.cfg"))).Select(p => p.ArtifactPath).ToList();
            ReportSections.Clear();
            ShowReports = true;
            _reportsWindowThread = SynchronizationContext.Current;
            try { ReportsText = await Task.Run(() => Build(usage, history, sections)); }
            finally { _reportsWindowThread = null; }
            // The final list in order (cards posted while building may still be queued).
            ReportSections.Clear();
            foreach (var section in sections) ReportSections.Add(section);
            OnPropertyChanged(nameof(HasNoReportCards));
            StatusText = Localizer.T("Reports ready. Nothing was changed.");
        }
        finally
        {
            IsScanning = false;
            IsBuildingReports = false;
        }
    }

    /// <summary>How many report cards Build can add; the progress bar's length.</summary>
    private const int ReportCardCount = 30;

    /// <summary>The window's thread while reports are made, so each card can be shown as it is ready.</summary>
    private SynchronizationContext? _reportsWindowThread;

    /// <summary>True while reports are made, so the page says so instead of staying blank.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoReportCards))]
    private bool _isBuildingReports;

    /// <summary>A route that can be typed in a terminal ("nvm uninstall 18.19.0"), not directions to follow ("Settings > Apps").</summary>
    private static bool IsCommand(string route) =>
        System.Text.RegularExpressions.Regex.IsMatch(route, @"^(nvm|fnm|volta|winget|docker|ollama|hf|huggingface-cli|npm|pip|dotnet|git)\s");

    /// <summary>Where Node and Java versions are looked for; null for this PC. Replaceable for tests.</summary>
    public RuntimeVersions.Roots? RuntimeRoots { get; init; }

    /// <summary>Running processes with their parents; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyList<ProcessEntry>> ListProcesses { get; init; } = AgentSessions.Snapshot;

    /// <summary>Which process listens on which port; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyDictionary<int, IReadOnlyList<int>>> ReadPorts { get; init; } = ListeningPorts.Read;

    /// <summary>Puppeteer and Playwright browser builds; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyList<TestBrowser>> ListTestBrowsers { get; init; } = () => TestBrowsers.ListAsync().GetAwaiter().GetResult();
    public Func<IReadOnlyList<CacheAge>> ListCacheAges { get; init; } = () => KeptCacheAges();

    /// <summary>
    /// How much of each package cache nothing has read for 90 days, kept for 10 minutes: Home's card and the
    /// Reports page ask the same question within seconds of each other, and each answer reads every cache file's
    /// dates (several seconds). Planning to free space forgets the kept answer first, since it acts on it.
    /// </summary>
    internal static IReadOnlyList<CacheAge> KeptCacheAges()
    {
        lock (CacheAgesGate)
        {
            if (_cacheAges is { } kept && DateTime.UtcNow - kept.Utc < TimeSpan.FromMinutes(10)) return kept.List;
            var list = CacheStaleness.MeasureKnown(LastAccessTracking.Detect(), DateTime.UtcNow);
            _cacheAges = (DateTime.UtcNow, list);
            return list;
        }
    }
    private static void ForgetCacheAges() { lock (CacheAgesGate) _cacheAges = null; }
    private static readonly object CacheAgesGate = new();
    private static (DateTime Utc, IReadOnlyList<CacheAge> List)? _cacheAges;
    public Func<IReadOnlyList<ModelCopy>> ListModelCopies { get; init; } = () => ModelSharing.Find();

    /// <summary>Model downloads that stopped part way; replaceable for tests. Reads the same folders as the models report.</summary>
    public Func<IReadOnlyList<UnfinishedDownload>>? UnfinishedDownloadsSource { get; init; }

    /// <summary>Model stores and caches worth moving to another drive; replaceable for tests (null reads this PC).</summary>
    public Func<IReadOnlyList<StoreMoveSuggestion>>? StoreMovesSource { get; init; }

    private IReadOnlyList<StoreMoveSuggestion> ListStoreMoves() => StoreMovesSource?.Invoke() ?? StoreMove.ForThisPc();

    private IReadOnlyList<UnfinishedDownload> ListUnfinishedDownloads() =>
        UnfinishedDownloadsSource?.Invoke() ?? ModelInventory.UnfinishedDownloads(DateTime.UtcNow, OllamaModelsFolder, HuggingFaceHubFolder);
    public Func<IReadOnlyList<WslCache>> ListWslCaches { get; init; } = () => WslCaches.FindAsync().GetAwaiter().GetResult();
    public Func<IReadOnlyList<AndroidSdkPart>> ListAndroidSdkParts { get; init; } = () => AndroidSdkParts.ListAsync().GetAwaiter().GetResult();

    private IReadOnlyList<string> _nodeModulesForReport = [];
    private IReadOnlyList<DevStorage.Core.Models.ProjectArtifact> _artifactsForReport = [];
    private IReadOnlyList<string> _pythonEnvsForReport = [];
    private IReadOnlyList<string> _gitReposForReport = [];
    private IReadOnlyList<IdleProject> _idleForReport = [];

    /// <summary>Replaceable for tests: archives made by hibernation.</summary>
    public Func<IReadOnlyList<ProjectHibernation.Archive>>? ListHibernated { get; init; }

    /// <summary>Replaceable for tests: editor extension folders no profile uses.</summary>
    public Func<IReadOnlyList<ExtensionLeftover>> ListExtensionLeftovers { get; init; } = () => EditorExtensionLeftovers.Find();

    /// <summary>Editor workspace folders for deleted projects; replaceable for tests.</summary>
    public Func<IReadOnlyList<WorkspaceLeftover>> ListWorkspaceLeftovers { get; init; } = () => EditorWorkspaceLeftovers.Find();

    /// <summary>Visual Studio component caches; replaceable for tests.</summary>
    public Func<IReadOnlyList<VisualStudioCache>> ListVsCaches { get; init; } = () => VisualStudioCaches.Find();

    /// <summary>iCloud folders on this PC with their downloaded size; replaceable for tests.</summary>
    public Func<IReadOnlyList<ICloudFolder>> ListICloud { get; init; } = () => ICloudSpace.Measure();

    /// <summary>Editors' state-database backup copies; replaceable for tests.</summary>
    public Func<IReadOnlyList<EditorStateBackup>> ListEditorBackups { get; init; } = () => EditorStateBackups.Find();

    private string Build(string usage, IReadOnlyList<Snapshot> history, List<ReportSectionViewModel> cards)
    {
        // Only sections with something in them: a heading for software that is not here is noise.
        var text = new StringBuilder();
        var stepTimer = System.Diagnostics.Stopwatch.StartNew();
        void Section(string heading)
        {
            if (text.Length > 0) text.AppendLine();
            text.AppendLine(heading);
        }

        // The card form of the same reports: each bar is that row's share of the largest row in its card.
        static List<ReportRowViewModel> Rows(IEnumerable<(long Bytes, string Title, string Detail, string? Command)> items)
        {
            var list = items.ToList();
            var max = Math.Max(1L, list.Count == 0 ? 1L : list.Max(i => i.Bytes));
            return list.Select(i => new ReportRowViewModel(i.Bytes > 0 ? LocationRowViewModel.FormatSize(i.Bytes) : "", i.Title, i.Detail, i.Command,
                i.Bytes > 0 ? (double)i.Bytes / max : 0)).ToList();
        }
        void Card(string heading, string note, IEnumerable<(long, string, string, string?)> items)
        {
            if (stepTimer.ElapsedMilliseconds > 2000) DevStorage.Core.Diagnostics.AppLog.Info($"Reports: '{heading}' took {stepTimer.ElapsedMilliseconds} ms");
            stepTimer.Restart();
            ProgressValue = Math.Min(ProgressMaximum, ProgressValue + 1);
            StatusText = Localizer.F("Building reports: {0} of about {1} done (last: {2})...", (int)ProgressValue, (int)ProgressMaximum, heading);
            var rows = Rows(items);
            if (rows.Count == 0 && note.Length == 0) return;
            var card = new ReportSectionViewModel(heading, note, rows);
            cards.Add(card);
            // Shown as soon as it is ready, so nobody waits for the slowest report to see the first.
            _reportsWindowThread?.Post(_ => { if (!ReportSections.Contains(card)) ReportSections.Add(card); }, null);
        }

        var models = ModelInventory.Analyse(OllamaModelsFolder, HuggingFaceHubFolder, LmStudioModelsFolders);
        if (models.Count > 0)
            Section(usage == "used" ? Localizer.T("Local AI models (dates are when each was last used)") : Localizer.T("Local AI models (dates are when each was last changed)"));
        foreach (var m in models.Take(15))
        {
            var when = m.LastUsedUtc is { } at ? at.ToLocalTime().ToString("d") : "";
            text.AppendLine($"  {LocationRowViewModel.FormatSize(m.Bytes),10}  {m.Tool}: {m.Name}  {when}");
            // The engine says "(then choose NAME)" for tools that ask; that part is put in the reader's language.
            var remove = System.Text.RegularExpressions.Regex.Replace(m.RemoveCommand, @"\(then choose (.+)\)$", x => "(" + Localizer.F("then choose {0}", x.Groups[1].Value) + ")");
            text.AppendLine("              " + Localizer.F("remove with: {0}", remove));
            if (m.OldVersions > 0)
                text.AppendLine("              " + Localizer.F("{0} older versions kept: {1}. hf cache prune removes only those.", m.OldVersions, LocationRowViewModel.FormatSize(m.OldVersionsBytes)));
            if (m.SharedWith.Count > 0)
                text.AppendLine("              " + Localizer.F("Same files as {0}; removing only this frees {1}.", string.Join(", ", m.SharedWith), LocationRowViewModel.FormatSize(m.FreedIfRemovedBytes ?? 0)));
            if (m.AlsoIn.Count > 0)
                text.AppendLine("              " + Localizer.F("stored twice: the same {0} is also in {1}", LocationRowViewModel.FormatSize(m.DuplicateBytes), string.Join(", ", m.AlsoIn)));
        }

        if (models.Count > 0)
            Card(Localizer.T("AI models"), Localizer.T("Each is removed with the program that downloaded it."),
                models.Take(15).Select(m =>
                {
                    var bits = new List<string> { m.Tool };
                    if (m.LastUsedUtc is { } at)
                        bits.Add(usage == "used" ? Localizer.F("last used {0}", at.ToLocalTime().ToString("d")) : Localizer.F("last changed {0}", at.ToLocalTime().ToString("d")));
                    if (m.OldVersions > 0) bits.Add(Localizer.F("{0} older versions kept: {1}", m.OldVersions, LocationRowViewModel.FormatSize(m.OldVersionsBytes)));
                    if (m.SharedWith.Count > 0) bits.Add(Localizer.F("removing only this frees {0}", LocationRowViewModel.FormatSize(m.FreedIfRemovedBytes ?? 0)));
                    if (m.AlsoIn.Count > 0) bits.Add(Localizer.F("stored twice: the same {0} is also in {1}", LocationRowViewModel.FormatSize(m.DuplicateBytes), string.Join(", ", m.AlsoIn)));
                    // Tools that ask which model to remove get the command alone; the model's name is on the row.
                    var cmd = System.Text.RegularExpressions.Regex.Replace(m.RemoveCommand, @"\s*\(then choose .+\)$", "");
                    if (!IsCommand(cmd)) bits.Add(cmd);
                    return (m.Bytes, m.Name, string.Join(" · ", bits), IsCommand(cmd) ? (string?)cmd : null);
                }));
        // Models with a folder of their own can be removed here, to the Recycle Bin.
        if (models.Count > 0 && cards.Count > 0 && cards[^1].Heading == Localizer.T("AI models"))
        {
            var shown = models.Take(15).ToList();
            var rows = cards[^1].Rows.Select((r, i) => i < shown.Count && shown[i].Folder is { } folder
                ? r with { RemovePath = folder, Bytes = shown[i].Bytes,
                           OldVersionsRepo = shown[i].Tool == "Hugging Face" && shown[i].OldVersions > 0 ? folder : null } : r).ToList();
            cards[^1] = cards[^1] with { Rows = rows };
        }

        // Model downloads that stopped part way (a day or more untouched): space no model can load.
        var unfinished = ListUnfinishedDownloads();
        if (unfinished.Count > 0)
        {
            Section(Localizer.T("Model downloads that stopped part way"));
            foreach (var d in unfinished)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(d.Bytes),10}  {d.Tool}: {(d.Model.Length > 0 ? d.Model : Path.GetFileName(d.Path))}  {d.Path}");
            Card(Localizer.T("Model downloads that stopped part way"),
                Localizer.T("No model can load these files. Downloading the same model again resumes or replaces them."),
                unfinished.Select(d => (d.Bytes, d.Model.Length > 0 ? $"{d.Tool}: {d.Model}" : d.Tool,
                    Localizer.F("untouched since {0}", d.LastWriteUtc.ToLocalTime().ToString("d")) + " · " + d.Path,
                    d.Tool == "Hugging Face" ? (string?)$"hf download {d.Model}" : null)));
        }

        // Ollama files no model uses any more: Ollama removes them itself when it starts (unless OLLAMA_NOPRUNE is set).
        var (unusedFiles, unusedBytes) = ModelInventory.OllamaUnused(DateTime.UtcNow, OllamaModelsFolder);
        if (unusedFiles > 0)
        {
            var route = ModelInventory.OllamaKeepsUnused
                ? Localizer.T("Ollama keeps them because OLLAMA_NOPRUNE is set; without it, Ollama removes them when it starts.")
                : Localizer.T("Ollama removes them itself when it starts: quit Ollama and open it again.");
            Section(Localizer.T("Ollama files no model uses"));
            text.AppendLine($"  {LocationRowViewModel.FormatSize(unusedBytes),10}  {route}");
            Card(Localizer.T("Ollama files no model uses"), route,
                [(unusedBytes, "Ollama", Localizer.F("{0} files", unusedFiles), (string?)null)]);
        }

        // Model stores and big caches on the system drive that another internal drive has room for: the tool's own setting moves them.
        var storeMoves = ListStoreMoves();
        if (storeMoves.Count > 0)
        {
            Section(Localizer.T("Models and caches that could live on another drive"));
            foreach (var s in storeMoves)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(s.Bytes),10}  {s.Tool}: {s.Path} -> {s.Target.Root}  ({s.Steps})");
            Card(Localizer.T("Models and caches that could live on another drive"),
                Localizer.T("Each program has its own setting for where it keeps these. Quit the program, move the folder, then point the setting at the new place. Sparewise moves nothing itself."),
                storeMoves.Select(s => (s.Bytes, $"{s.Tool} → {s.Target.Root}",
                    Localizer.F("setting: {0}", s.Setting) + " · " + s.Path,
                    s.Steps.IndexOf("run: ", StringComparison.Ordinal) is var i and >= 0 ? (string?)s.Steps[(i + 5)..].Split(" and start", 2)[0] : null)));
        }

        // The same weights kept by two tools: stored once with a hard link, after one confirmation.
        if (models.Any(m => m.AlsoIn.Count > 0) && ListModelCopies() is { Count: > 0 } copies)
        {
            Section(Localizer.T("AI models stored twice (the same file in two programs)"));
            foreach (var c in copies)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(c.Bytes),10}  {c.LinkTool}: {c.LinkModel} = {c.KeepTool}: {c.KeepModel}");
            Card(Localizer.T("AI models stored twice"), Localizer.T("Store once keeps both programs working and stores the bytes one time. Undo gives each its own copy again."),
                copies.Select(c => (c.Bytes, $"{c.LinkTool}: {c.LinkModel}", Localizer.F("same file as {0}", $"{c.KeepTool}: {c.KeepModel}"), (string?)null)));
            cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => r with { ShareCopy = copies[i] }).ToList() };
        }

        // Caches cleared and full again within a week: clearing them again frees nothing that lasts.
        var growsBack = RegrowthAdvice.Find(history);
        if (growsBack.Count > 0)
        {
            Section(Localizer.T("Caches that fill up again within a week"));
            foreach (var g in growsBack)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(g.SizeBeforeBytes),10}  {g.Name}  " + AdviceText(g.Advice));
            Card(Localizer.T("Caches that grow back"), Localizer.T("Clearing these again frees space only for a few days. What lasts longer:"),
                growsBack.Select(g => (g.SizeBeforeBytes, Localizer.T(g.Name), Localizer.F("full again in about {0} days", Math.Max(1, (int)Math.Round(g.DaysToRefill))) + " · " + AdviceText(g.Advice), (string?)null)));
        }

        // The part of each package cache nothing has read for 90 days: usually most of it.
        var ages = ListCacheAges();
        if (ages.Count > 0)
        {
            Section(Localizer.T("Package caches: the part nothing has read for 90 days"));
            foreach (var a in ages)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(a.StaleBytes),10}  {a.Name}  " + Localizer.F("of {0}", LocationRowViewModel.FormatSize(a.TotalBytes)));
            Card(Localizer.T("Unused parts of package caches"), Localizer.T("Measured file by file from when Windows says each was last read. Usually old versions nothing uses any more."),
                ages.Select(a => (a.StaleBytes, Localizer.T(a.Name), Localizer.F("of {0}; {1} files not read for 90 days", LocationRowViewModel.FormatSize(a.TotalBytes), a.StaleFiles.ToString("N0")),
                    CacheStaleness.PartlyClearable.Contains(a.LocationId) ? null : CacheStaleness.ToolCommandFor(a.LocationId))));
            cards[^1] = cards[^1] with
            {
                Rows = cards[^1].Rows.Select((r, i) => CacheStaleness.PartlyClearable.Contains(ages[i].LocationId) ? r with { UnusedPart = ages[i] } : r).ToList()
            };
        }

        var downloads = DownloadsProvenance.Analyse(DownloadsFolder);
        if (downloads.Files.Count > 0)
        {
            Section(Localizer.T("Large downloads (where Windows recorded they came from; not checked whether still available)"));
            foreach (var f in downloads.Files.Take(10))
                text.AppendLine($"  {LocationRowViewModel.FormatSize(f.Bytes),10}  {Path.GetFileName(f.Path)}" +
                                (DownloadDetail(f) is { Length: > 0 } detail ? "  (" + detail + ")" : ""));
            text.AppendLine("  " + Localizer.T("Downloads is never removed by this tool; delete what you no longer need yourself."));
            Card(Localizer.T("Big downloads"), Localizer.T("Downloads is never removed by this tool; delete what you no longer need yourself."),
                downloads.Files.Take(10).Select(f => (f.Bytes, Path.GetFileName(f.Path), DownloadDetail(f), (string?)null)));
        }

        // Large media: listing only (fast); duplicates are in the CLI, which reads files.
        var media = MediaReport.AnalyseAsync(MediaFolders, findDuplicates: false).GetAwaiter().GetResult();
        if (media.Largest.Count > 0)
            Section(Localizer.T("Large videos and photos (your own files; never removed by this tool)"));
        foreach (var m in media.Largest.Take(10))
            text.AppendLine($"  {LocationRowViewModel.FormatSize(m.Bytes),10}  {Path.GetFileName(m.Path)}  " + Localizer.F("last opened {0}", m.LastUsedUtc.ToLocalTime().ToString("d")) +
                            (m.CloudOnly ? "  (" + Localizer.T("in the cloud only") + ")" : ""));

        if (media.Largest.Count > 0)
            Card(Localizer.T("Videos and photos"), Localizer.T("Your own files; never removed by this tool."),
                media.Largest.Take(10).Select(m => (m.Bytes, Path.GetFileName(m.Path),
                    Localizer.F("last opened {0}", m.LastUsedUtc.ToLocalTime().ToString("d")) + (m.CloudOnly ? " · " + Localizer.T("in the cloud only") : ""), (string?)null)));

        var growth = GrowthWindow.Select(history, 30);
        if (growth is { Growers.Count: > 0 })
        {
            // Under a day of history is not "the last 0 days": it is since the earlier scan.
            Section(growth.ActualDays < 1
                ? Localizer.T("What grew most since the earlier scan today")
                : Localizer.N((int)Math.Round(growth.ActualDays), "What grew most over the last {0} day", "What grew most over the last {0} days"));
            foreach (var g in growth.Growers.Take(8))
                text.AppendLine($"  +{LocationRowViewModel.FormatSize(g.DeltaBytes),10}  {Localizer.T(g.DisplayName)}");
            Card(growth.ActualDays < 1
                    ? Localizer.T("What grew most since the earlier scan today")
                    : Localizer.N((int)Math.Round(growth.ActualDays), "What grew most over the last {0} day", "What grew most over the last {0} days"),
                "", growth.Growers.Take(8).Select(g => (g.DeltaBytes, Localizer.T(g.DisplayName), "", (string?)null)));
        }

        if (IncludeDocker)
        {
            // Docker appears only when it is installed: stopped (worth starting to see what it holds) or with something to reclaim.
            var docker = DockerReclaimable.Analyse();
            var stopped = !docker.Running && docker.Problem?.StartsWith("Docker is not running", StringComparison.Ordinal) == true;
            var reclaimable = docker.Usage.Where(u => u.ReclaimableBytes > 0).ToList();
            if (stopped || reclaimable.Count > 0)
            {
                Section("Docker");
                if (stopped) text.AppendLine("  " + Localizer.T("Docker is not running. Start Docker Desktop to see what is reclaimable."));
                Card("Docker", stopped ? Localizer.T("Docker is not running. Start Docker Desktop to see what is reclaimable.") : "",
                    reclaimable.Select(u => (u.ReclaimableShownBytes, u.Type,
                        u.Caution is null ? Localizer.T("reclaimable")
                                          : Localizer.T("Volumes can hold databases and other data that exists only here. Check docker volume ls before pruning."),
                        u.Command)));
                foreach (var u in reclaimable)
                {
                    text.AppendLine($"  {LocationRowViewModel.FormatSize(u.ReclaimableShownBytes),10}  " + Localizer.F("reclaimable in {0}: {1}", u.Type, u.Command));
                    // Volumes are the only kind with a caution (DockerUsage.Caution); written out so it is translated.
                    if (u.Caution is not null)
                        text.AppendLine("              " + Localizer.T("Volumes can hold databases and other data that exists only here. Check docker volume ls before pruning."));
                }
            }
        }

        var allRuntimes = RuntimeVersions.FindAsync(RuntimeRoots).GetAwaiter().GetResult();
        var runtimes = allRuntimes.Where(r => r.Kind is not (RuntimeKind.Python or RuntimeKind.Rust)).ToList();
        if (runtimes.Count > 0)
            Section(Localizer.T("Node and Java versions (older patches of the same major version are marked; a project may still need one)"));
        foreach (var r in runtimes)
            text.AppendLine(RuntimeLine(r));
        if (runtimes.Count > 0)
            Card(Localizer.T("Node and Java versions"), Localizer.T("A project may still need an older one."), runtimes.Select(RuntimeRow));

        var pythons = allRuntimes.Where(r => r.Kind == RuntimeKind.Python).ToList();
        if (pythons.Count > 0)
        {
            Section(Localizer.T("Python versions"));
            foreach (var r in pythons)
                text.AppendLine(RuntimeLine(r));
            Card(Localizer.T("Python versions"), Localizer.T("A project may still need an older one."), pythons.Select(RuntimeRow));
        }

        var rusts = allRuntimes.Where(r => r.Kind == RuntimeKind.Rust).ToList();
        if (rusts.Count > 0)
        {
            Section(Localizer.T("Rust toolchains"));
            foreach (var r in rusts)
                text.AppendLine(RuntimeLine(r));
            Card(Localizer.T("Rust toolchains"), Localizer.T("Each is 1 to 3 GB. The default is in use; an older dated nightly has a newer one beside it. A project may pin an older one."), rusts.Select(RuntimeRow));
        }

        string RuntimeLine(RuntimeVersion r) =>
            $"  {LocationRowViewModel.FormatSize(r.Bytes),10}  {r.Kind} {r.Version} ({r.Manager})" +
            (r.InUse ? "  " + Localizer.T("in use") : r.Superseded ? "  " + Localizer.T("newer patch installed") : "") + "  " + Localizer.F("remove with: {0}", r.RemoveWith);

        (long, string, string, string?) RuntimeRow(RuntimeVersion r) => (r.Bytes, $"{r.Kind} {r.Version}",
            r.Manager + (r.InUse ? " · " + Localizer.T("in use") : r.Superseded ? " · " + Localizer.T("newer patch installed") : "") +
            (IsCommand(r.RemoveWith) ? "" : " · " + r.RemoveWith),
            IsCommand(r.RemoveWith) ? r.RemoveWith : null);

        var processes = ListProcesses();

        // Each AI tool in one place: running or not, what its folders hold, and how much that grew this week. From the
        // scans already recorded and the names of running programs; nothing is measured again or changed here.
        var ordered = history.OrderBy(s => s.TakenAtUtc).ToList();
        var aiTools = AiToolActivity.Report(ordered.LastOrDefault(), GrowthWindow.Select(ordered, 7)?.Baseline, processes.Select(p => p.Name));
        if (aiTools.Count > 0)
        {
            string AiDetail(AiToolUsage t) => string.Join("  ·  ", new[]
            {
                t.Running ? Localizer.T("running now") : t.HostRunning ? Localizer.T("inside VS Code") : "",
                t.GrowthBytes is > 0 and var g ? Localizer.F("+{0} in the last {1} days", LocationRowViewModel.FormatSize(g), Math.Max(1, Math.Round(t.GrowthDays ?? 0))) : ""
            }.Where(s => s.Length > 0));
            Section(Localizer.T("AI tools"));
            foreach (var t in aiTools)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(t.Bytes),10}  {t.Tool.Name}  {AiDetail(t)}");
            Card(Localizer.T("AI tools"), Localizer.T("Which AI tools are on this PC, how much each keeps, and how much that grew in the last 7 days. Nothing here is removed; each item says where its files are managed."),
                aiTools.Select(t => (t.Bytes, t.Tool.Name, AiDetail(t), (string?)null)));
        }

        // AI agents with everything they started, and developer processes left running: memory, not disk,
        // but the same "what is quietly using my PC" question. Only when there is something to say.
        var agents = AgentSessions.Sessions(processes, ReadPorts());
        var left = AgentSessions.Orphans(processes, AgentSessions.StartedAfter);
        if (agents.Count > 0 || left.Count > 0)
        {
            Section(Localizer.T("Memory used by AI agents, with everything they started"));
            foreach (var a in agents)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(a.Bytes),10}  {a.Agent}" + (a.Started.Count > 0 ? "  " + Localizer.F("started: {0}", string.Join(", ", a.Started)) : ""));
            foreach (var o in left)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(o.Bytes),10}  {o.Name}  " + Localizer.T("still running after what started it closed"));
            var before = cards.Count;
            Card(Localizer.T("AI agents and memory"), Localizer.T("Close an agent's session to get its memory back. A process left running after what started it closed can be ended here."),
                agents.Select(a => (a.Bytes, a.Agent, a.Started.Count > 0 ? Localizer.F("started: {0}", string.Join(", ", a.Started)) : "", (string?)null))
                    .Concat(left.Select(o => (o.Bytes, o.Name, Localizer.T("still running after what started it closed"), (string?)null))));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => i >= agents.Count && i - agents.Count < left.Count ? r with { EndProcess = left[i - agents.Count] } : r).ToList() };
        }

        // Browser builds for automated tests: only worth a section when older builds are there.
        var browsers = ListTestBrowsers();
        if (browsers.Any(b => !b.Newest))
        {
            Section(Localizer.T("Browsers for automated tests (Puppeteer, Playwright): the newest of each is what current projects use"));
            foreach (var b in browsers)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(b.Bytes),10}  {b.Tool} {b.Browser} {b.Version}" +
                    (b.Newest ? "  " + Localizer.T("newest") : "  " + Localizer.F("get it back with: {0}", b.GetBackCommand)));
            Card(Localizer.T("Browsers for automated tests"), Localizer.T("Older builds only serve projects on an older Puppeteer or Playwright, which can download them again."),
                browsers.Select(b => (b.Bytes, $"{b.Tool} {b.Browser} {b.Version}", b.Newest ? Localizer.T("newest") : b.Path, (string?)null)));
        }

        // Caches inside running WSL distributions: invisible from Windows, where WSL is one big disk.
        var wsl = ListWslCaches();
        if (wsl.Count > 0)
        {
            Section(Localizer.T("Caches inside WSL (running distributions only; clear each inside WSL)"));
            foreach (var c in wsl)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(c.Bytes),10}  {c.Distro}: {c.Name} ({c.LinuxPath})");
            Card(Localizer.T("Caches inside WSL"), Localizer.T("Run the command inside WSL. The space returns to Windows once the distribution's disk is sparse (WSL page)."),
                wsl.Select(c => (c.Bytes, $"{c.Distro}: {c.Name}", c.LinuxPath, (string?)c.Command)));
        }

        // Android SDK parts: only worth a section when older versions are there.
        var sdkParts = ListAndroidSdkParts();
        if (sdkParts.Any(p => !p.Newest))
        {
            Section(Localizer.T("Android SDK parts: emulator images, NDKs, platforms and build tools; the newest of each is marked"));
            foreach (var p in sdkParts)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(p.Bytes),10}  {p.Kind}: {p.Name}" + (p.Newest ? "  " + Localizer.T("newest") : ""));
            Card(Localizer.T("Android SDK parts"), Localizer.T("Remove older ones in Android Studio > SDK Manager, or with the command shown. A project that needs one downloads it again."),
                sdkParts.Select(p => (p.Bytes, $"{p.Kind}: {p.Name}", p.Newest ? Localizer.T("newest") : "", p.Newest ? null : (string?)p.RemoveCommand)));
        }

        // The same npm package at the same version in several scanned projects: pnpm would keep one copy.
        if (_nodeModulesForReport.Count >= 2)
        {
            var npm = PackageCopiesReport.From(new NodeModulesAnalyzer().AnalyseAsync(_artifactsForReport).GetAwaiter().GetResult());
            if (npm.ExtraBytes > 0)
            {
                Section(Localizer.F("npm packages stored again in {0} projects: at least {1} (pnpm keeps one copy for all)",
                    npm.Projects, LocationRowViewModel.FormatSize(npm.ExtraBytes)));
                foreach (var p in npm.Packages.Take(15))
                    text.AppendLine($"  {LocationRowViewModel.FormatSize(p.ExtraBytes),10}  {p.Name}@{p.Version} ×{p.Copies}");
                Card(Localizer.T("npm packages stored again"),
                    Localizer.F("At least {0} is the same package at the same version in more than one project. pnpm keeps one copy for every project: install it with npm install -g pnpm, then run pnpm import and pnpm install in a project.",
                        LocationRowViewModel.FormatSize(npm.ExtraBytes)),
                    npm.Packages.Take(15).Select(p => (p.ExtraBytes, $"{p.Name}@{p.Version}", Localizer.F("in {0} projects", p.Copies), (string?)null)));
            }
        }

        // Idle projects: unchanged for six months, still holding what rebuilds; hibernate packs each into one archive.
        if (_idleForReport.Count > 0)
        {
            Section(Localizer.F("Projects unchanged for six months: {0} that rebuilds", LocationRowViewModel.FormatSize(_idleForReport.Sum(p => p.RebuildableBytes))));
            foreach (var p in _idleForReport)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(p.RebuildableBytes),10}  {p.Path}  ({p.LastChangedUtc.ToLocalTime():d})");
            var before = cards.Count;
            Card(Localizer.T("Projects you have not touched for six months"),
                Localizer.T("Whole repositories, idle as a whole. Hibernate packs one into a single checked archive without what rebuilds, then moves it to the Recycle Bin; restore it here later. Clear build folders of idle projects, in the projects list, works folder by folder, so it can find more."),
                _idleForReport.Select(p => (p.RebuildableBytes, Path.GetFileName(p.Path), Localizer.F("{0}  ·  last changed {1}", p.Path, p.LastChangedUtc.ToLocalTime().ToString("d")), (string?)null)));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => r with { HibernatePath = _idleForReport[i].Path }).ToList() };
        }

        // Projects hibernated earlier: restore one where it was, with the command that rebuilds what was left out.
        var hibernated = (ListHibernated ?? (() => ProjectHibernation.ListArchives(HibernationFolder)))();
        if (hibernated.Count > 0)
        {
            Section(Localizer.T("Hibernated projects"));
            foreach (var h in hibernated)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(h.Bytes),10}  {h.OriginalPath}  ({h.MadeUtc.ToLocalTime():d})");
            var before = cards.Count;
            Card(Localizer.T("Hibernated projects"),
                Localizer.T("Projects packed into one archive without what rebuilds. Restore puts one back where it was; the archive stays until you remove it."),
                hibernated.Select(h => (h.Bytes, Path.GetFileName(h.OriginalPath), h.OriginalThere ? Localizer.T("the folder is there again; restore is not offered") : h.OriginalPath, (string?)null)));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => hibernated[i].OriginalThere ? r : r with { RestoreArchive = hibernated[i].Path }).ToList() };
        }

        // Editor extension folders no profile uses: old versions after updates, unfinished installs.
        var leftovers = ListExtensionLeftovers();
        if (leftovers.Count > 0)
        {
            var total = leftovers.Sum(l => l.Bytes);
            Section(Localizer.F("Editor extension folders no longer used: {0}", LocationRowViewModel.FormatSize(total)));
            foreach (var l in leftovers)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(l.Bytes),10}  {l.Editor}: {l.Name}");
            var before = cards.Count;
            Card(Localizer.T("Editor extension folders no longer used"),
                Localizer.T("Older versions kept after updates, and installs that did not finish, in VS Code, Cursor or Windsurf. No profile uses them; installed extensions stay.") +
                (leftovers.Any(l => l.Editor == "JetBrains")
                    ? " " + Localizer.T("JetBrains: caches of an older IDE version that a newer one replaced, unused for 30 days. Settings stay.") : ""),
                leftovers.Select(l => (l.Bytes, $"{l.Editor}: {l.Name}", l.Unfinished ? Localizer.T("install that did not finish") : Localizer.T("older version"), (string?)null)));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => r with { RemovePath = leftovers[i].Path, Bytes = leftovers[i].Bytes, RemovesExtension = true }).ToList() };
        }

        // Editors' second copy of their state database (Cursor's can be many GB): the live database stays.
        var backups = ListEditorBackups();
        if (backups.Count > 0)
        {
            Section(Localizer.F("Editor database backup copies: {0}", LocationRowViewModel.FormatSize(backups.Sum(b => b.Bytes))));
            foreach (var b in backups)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(b.Bytes),10}  {b.Editor}: {b.Path}");
            var before = cards.Count;
            Card(Localizer.T("Editor database backup copies"),
                Localizer.T("VS Code, Cursor and Windsurf keep a full second copy of their database (chats, window state) in case the first is damaged. Only the copy can go; the database stays."),
                backups.Select(b => (b.Bytes, $"{b.Editor}: {Path.GetFileName(b.Path)}", Path.GetDirectoryName(b.Path) ?? "", (string?)null)));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => r with { RemovePath = backups[i].Path, Bytes = backups[i].Bytes, RemovesEditorBackup = true }).ToList() };
        }

        // Editor workspace folders for projects that no longer exist; the ones holding AI chats are shown, never offered.
        var workspaces = ListWorkspaceLeftovers().Where(w => w.Bytes >= 1024 * 1024).ToList();
        if (workspaces.Count > 0)
        {
            Section(Localizer.F("Editor folders for deleted projects: {0}", LocationRowViewModel.FormatSize(workspaces.Sum(w => w.Bytes))));
            foreach (var w in workspaces)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(w.Bytes),10}  {w.Editor}: {w.Project}");
            var before = cards.Count;
            Card(Localizer.T("Editor folders for deleted projects"),
                Localizer.T("VS Code, Cursor and Windsurf keep a folder for every project opened. These are for projects whose folder no longer exists. Ones holding AI chats are only shown: those chats are not kept anywhere else."),
                workspaces.Select(w => (w.Bytes, $"{w.Editor}: {Path.GetFileName(w.Project)}",
                    w.HasChats ? Localizer.T("holds AI chats, kept") + " · " + w.Project : w.Project, (string?)null)));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => workspaces[i].HasChats ? r : r with { RemovePath = workspaces[i].Path, Bytes = workspaces[i].Bytes, RemovesWorkspace = true }).ToList() };
        }

        // Visual Studio's component cache per installed version: made again at its next start.
        var vsCaches = ListVsCaches();
        if (vsCaches.Count > 0)
        {
            Section(Localizer.F("Visual Studio component caches: {0}", LocationRowViewModel.FormatSize(vsCaches.Sum(c => c.Bytes))));
            foreach (var c in vsCaches)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(c.Bytes),10}  Visual Studio {c.Version}: {c.Path}");
            var before = cards.Count;
            Card(Localizer.T("Visual Studio component caches"),
                Localizer.T("Each installed version of Visual Studio keeps one. It is made again when Visual Studio starts; settings and extensions are elsewhere and stay."),
                vsCaches.Select(c => (c.Bytes, $"Visual Studio {c.Version}", c.Path, (string?)null)));
            if (cards.Count > before)
                cards[^1] = cards[^1] with { Rows = cards[^1].Rows.Select((r, i) => r with { RemovePath = vsCaches[i].Path, Bytes = vsCaches[i].Bytes, RemovesVsCache = true }).ToList() };
        }

        // iCloud Drive and iCloud Photos downloaded to this PC: the person's own files, shown with iCloud's own route.
        var icloud = ListICloud();
        if (icloud.Count > 0)
        {
            Section(Localizer.F("iCloud files kept on this PC: {0}", LocationRowViewModel.FormatSize(icloud.Sum(f => f.LocalBytes))));
            foreach (var f in icloud)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(f.LocalBytes),10}  {f.Name}: {f.Path}");
            Card(Localizer.T("iCloud files kept on this PC"),
                Localizer.T("Your own photos and files, downloaded by iCloud for Windows. Nothing here is removed. To keep them in iCloud only, open iCloud for Windows and turn on Optimise storage, or right-click a folder and choose Free up space."),
                icloud.Select(f => (f.LocalBytes, f.Name, f.Path, (string?)null)));
        }

        // Git repositories with many loose objects: git gc packs them, history intact.
        var loose = GitLooseObjects.Measure(_gitReposForReport);
        if (loose.Count > 0)
        {
            Section(Localizer.F("Git repositories with loose objects: {0}", LocationRowViewModel.FormatSize(loose.Sum(r => r.LooseBytes))));
            foreach (var r in loose)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(r.LooseBytes),10}  {r.Repository}");
            Card(Localizer.T("Git repositories with loose objects"),
                Localizer.T("Git saves each new file version separately and packs them only now and then. Run the command to pack them; the history stays complete, and packing usually takes much less space."),
                loose.Select(r => (r.LooseBytes, Path.GetFileName(r.Repository), Localizer.F("{0} loose objects", r.LooseCount), (string?)r.Command)));
        }

        // Git LFS stores: every downloaded version of large files; git lfs prune drops old ones the server also has.
        var lfs = GitLfsObjects.Measure(_gitReposForReport);
        if (lfs.Count > 0)
        {
            Section(Localizer.F("Git LFS files kept on this PC: {0}", LocationRowViewModel.FormatSize(lfs.Sum(r => r.LfsBytes))));
            foreach (var r in lfs)
                text.AppendLine($"  {LocationRowViewModel.FormatSize(r.LfsBytes),10}  {r.Repository}");
            Card(Localizer.T("Git LFS files kept on this PC"),
                Localizer.T("Git LFS keeps every version of large files it downloaded. Its command removes old versions the server also has; the files you work with stay."),
                lfs.Select(r => (r.LfsBytes, Path.GetFileName(r.Repository), Localizer.F("{0} files", r.LfsCount), (string?)r.Command)));
        }

        // The same Python package at the same version in several virtual environments: uv would keep one copy.
        if (_pythonEnvsForReport.Count >= 2)
        {
            var py = PackageCopiesReport.From(new PythonEnvironmentAnalyzer().AnalyseAsync(_artifactsForReport).GetAwaiter().GetResult());
            if (py.ExtraBytes > 0)
            {
                Section(Localizer.F("Python packages installed again in {0} environments: {1} (uv keeps one copy for all)",
                    py.Projects, LocationRowViewModel.FormatSize(py.ExtraBytes)));
                foreach (var p in py.Packages.Take(15))
                    text.AppendLine($"  {LocationRowViewModel.FormatSize(p.ExtraBytes),10}  {p.Name} {p.Version} ×{p.Copies}");
                Card(Localizer.T("Python packages installed again"),
                    Localizer.F("{0} is the same package at the same version in more than one environment. uv keeps one copy and links it into each: install it with pip install uv, then create environments with uv venv and install with uv pip install.",
                        LocationRowViewModel.FormatSize(py.ExtraBytes)),
                    py.Packages.Take(15).Select(p => (p.ExtraBytes, $"{p.Name} {p.Version}", Localizer.F("in {0} environments", p.Copies), (string?)null)));
            }
        }

        if (text.Length == 0)
            text.AppendLine(Localizer.T("Nothing to report: no local AI models, large downloads or videos, Docker, or extra Node and Java versions on this PC."));
        return text.ToString();
    }

    /// <summary>Where a download came from, and for a model file that a local AI tool may load it from there.</summary>
    private static string DownloadDetail(DownloadedFile f)
    {
        var from = f.SourceHost is null ? "" : Localizer.F("from {0}", f.SourceHost);
        if (!f.LooksLikeAiModel) return from;
        var model = Localizer.T("AI model file: a tool such as KoboldCpp may load it from here");
        return from.Length == 0 ? model : model + "; " + from;
    }
}
