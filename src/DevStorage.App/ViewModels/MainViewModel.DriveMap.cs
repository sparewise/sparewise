using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>One tile of the drive map: a folder, or the files sitting directly in the open folder.</summary>
public sealed record DriveTileViewModel
{
    public required FolderNode? Folder { get; init; }
    public required string Name { get; init; }
    public required string Size { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public required string Colour { get; init; }

    /// <summary>This tile's part of the folder being shown, from 0 to 1.</summary>
    public double Share { get; init; }

    public bool ShowLabel => Width >= 64 && Height >= 30;
    public bool CanOpen => Folder is { Children.Count: > 0 };
    public string ToolTip => CanOpen
        ? Localizer.F("{0}: {1}, {2} of this folder. Choose to open it.", Name, Size, Percent(Share))
        : Localizer.F("{0}: {1}, {2} of this folder.", Name, Size, Percent(Share));

    private static string Percent(double share) => share < 0.01 ? "<1%" : share.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);
}

/// <summary>One line of the list under the drive map.</summary>
public sealed record DriveRowViewModel(FolderNode Folder, string Name, string Size, double Share, string Detail)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;
}

/// <summary>
/// The drive map: every folder on a drive with its size, like WizTree or
/// TreeSize, so nothing using space is out of sight. Read only: it lists
/// folders and never opens a file, so "last used" dates stay true.
/// </summary>
public sealed partial class MainViewModel
{
    // Bright tiles with dark labels, like the storage map, so labels stay readable.
    private static readonly string[] DriveColours =
        ["#FF6AAFEA", "#FFA992EC", "#FFE3B25C", "#FF5CC98A", "#FFE68A8A", "#FF7FD1D1", "#FFD8A0D0", "#FFA5AEBB"];

    private const string FilesHereColour = "#FF8A93A0";

    /// <summary>The colours of "Can it come back?", used for the drive map's blocks so both pages read the same.</summary>
    public static string KindColour(DevStorage.Core.Analysis.Comeback kind) => kind switch
    {
        DevStorage.Core.Analysis.Comeback.Rebuilds => "#FF5CC98A",
        DevStorage.Core.Analysis.Comeback.Downloadable => "#FF6AAFEA",
        DevStorage.Core.Analysis.Comeback.Windows => "#FFA5AEBB",
        _ => OnlyHereColour
    };

    /// <summary>Your own files and app data: a warm amber that says "yours", not a warning red.</summary>
    public const string OnlyHereColour = "#FFE8C27A";

    private Dictionary<string, DevStorage.Core.Analysis.Comeback>? _mapRules;
    private string? _mapRulesRoot;

    /// <summary>The "Can it come back?" rules for the mapped drive: known locations and installed programs' folders.</summary>
    private Dictionary<string, DevStorage.Core.Analysis.Comeback> MapRules()
    {
        var root = Path.GetPathRoot(_mapRoot?.FullPath ?? "C:\\") ?? "C:\\";
        if (_mapRules is not null && _mapRulesRoot == root) return _mapRules;
        var known = Locations
            .Select(l => (Path: FolderPathResolver.Resolve(l.PathTemplate), Kind: DevStorage.Core.Analysis.Replaceability.KindOf(l)))
            .Where(l => l.Path is not null).Select(l => (l.Path!, l.Kind));
        var installs = AppRows.Select(r => r.App.InstallLocation).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!);
        _mapRulesRoot = root;
        return _mapRules = DevStorage.Core.Analysis.Replaceability.Index(DevStorage.Core.Analysis.Replaceability.RulesFor(root, known, installs));
    }

    public ObservableCollection<string> MapDrives { get; } = [];
    public ObservableCollection<DriveTileViewModel> DriveTiles { get; } = [];
    public ObservableCollection<DriveRowViewModel> DriveRows { get; } = [];

    /// <summary>The trail from the drive to the open folder, for going back up.</summary>
    public ObservableCollection<FolderNode> DriveTrail { get; } = [];

    [ObservableProperty] private string? _selectedMapDrive;
    [ObservableProperty] private bool _isMappingDrive;
    [ObservableProperty] private string _driveMapStatus = Localizer.T("Choose a drive and Map it to see every folder by size. It only reads folder listings; nothing is changed.");
    [ObservableProperty] private string _driveMapFolderTitle = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDriveMapIntro))]
    private bool _hasDriveMap;

    public bool ShowDriveMapIntro => !HasDriveMap && !_showingLiveMap;

    /// <summary>True while live tiles are drawn during mapping, before the finished map exists.</summary>
    private bool _showingLiveMap;

    private FolderNode? _openFolder;

    // What grew: the map this one is compared with, and this map's root.
    private DevStorage.Core.History.MapSnapshot? _mapBaseline;
    private FolderNode? _mapRoot;

    /// <summary>Where earlier maps are kept; a temp folder in tests.</summary>
    public string MapHistoryFolder { get; init; } = Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "map-history");

    /// <summary>The clock for comparing maps; fixed in tests.</summary>
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    /// <summary>An earlier map exists to compare with, so "Show what grew" can be offered.</summary>
    [ObservableProperty] private bool _canShowGrowth;

    /// <summary>Colour the tiles by how much each folder grew, instead of one colour each.</summary>
    [ObservableProperty] private bool _showGrowth;
    partial void OnShowGrowthChanged(bool value) => LayoutDriveMap();
    private CancellationTokenSource? _mapCts;
    private (double Width, double Height) _driveMapSize = (0, 0);

    /// <summary>
    /// Every drive that is ready, read again each time the map opens, so a USB drive or SD card
    /// plugged in since shows up: fixed, removable and network (mapped) drives. A folder chosen
    /// with Map a folder (a network share too) stays in the list.
    /// </summary>
    private void LoadMapDrives()
    {
        var chosen = MapDrives.Where(d => !IsDriveRoot(d)).ToList();
        var keep = SelectedMapDrive;
        MapDrives.Clear();
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network && d.IsReady))
                MapDrives.Add(d.RootDirectory.FullName);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        foreach (var c in chosen) MapDrives.Add(c);
        if (keep is not null && MapDrives.Contains(keep)) SelectedMapDrive = keep;
        else if (keep is not null && !IsDriveRoot(keep)) { MapDrives.Add(keep); SelectedMapDrive = keep; }

        var system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
        SelectedMapDrive ??= MapDrives.FirstOrDefault(d => string.Equals(d, system, StringComparison.OrdinalIgnoreCase))
                             ?? MapDrives.FirstOrDefault();
    }

    private bool CanMapDrive() => !IsMappingDrive && !string.IsNullOrEmpty(SelectedMapDrive);

    private static bool IsDriveRoot(string path) => string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps one folder instead of a whole drive, a network share (\\server\share) too.</summary>
    [RelayCommand(CanExecute = nameof(CanMapFolder))]
    private async Task MapFolderAsync()
    {
        var folder = _folderPicker.PickFolder(Localizer.T("Choose a folder or network share to map"));
        if (folder is null || !Directory.Exists(folder)) return;
        if (!MapDrives.Contains(folder)) MapDrives.Add(folder);
        SelectedMapDrive = folder;
        await MapDriveCommand.ExecuteAsync(null);
    }

    private bool CanMapFolder() => !IsMappingDrive;

    /// <summary>Opens the drive map on a folder chosen in File Explorer ("Map with Sparewise") and maps it.</summary>
    public async Task MapFolderFromExplorerAsync(string folder)
    {
        if (!Directory.Exists(folder) || IsMappingDrive) return;
        Section = AppSection.DriveMap;
        if (!MapDrives.Contains(folder)) MapDrives.Add(folder);
        SelectedMapDrive = folder;
        await MapDriveCommand.ExecuteAsync(null);
    }

    partial void OnSelectedMapDriveChanged(string? value)
    {
        MapDriveCommand.NotifyCanExecuteChanged();
        FastMapCommand.NotifyCanExecuteChanged();
    }
    partial void OnIsMappingDriveChanged(bool value)
    {
        MapDriveCommand.NotifyCanExecuteChanged();
        MapFolderCommand.NotifyCanExecuteChanged();
        FastMapCommand.NotifyCanExecuteChanged();
        CheckComebackCommand.NotifyCanExecuteChanged();
        FindDuplicatesHereCommand.NotifyCanExecuteChanged();
        FindLargeFilesHereCommand.NotifyCanExecuteChanged();
        FindSimilarPhotosHereCommand.NotifyCanExecuteChanged();
        FindSimilarVideosHereCommand.NotifyCanExecuteChanged();
        FindLeftoversHereCommand.NotifyCanExecuteChanged();
        RefreshSearchCommands();
    }

    /// <summary>The fast-map button's own words, before its bracket, in the reader's language ("Map faster").</summary>
    private static string FastMapButtonName()
    {
        var label = Localizer.T("Map faster (asks for administrator permission once)");
        var cut = label.IndexOfAny(['(', '（']);
        return (cut > 0 ? label[..cut] : label).Trim();
    }

    /// <summary>Maps the chosen drive, or any folder a test or caller sets.</summary>
    [RelayCommand(CanExecute = nameof(CanMapDrive))]
    private async Task MapDriveAsync()
    {
        var root = SelectedMapDrive;
        if (string.IsNullOrEmpty(root)) return;

        IsMappingDrive = true;
        _mapCts = new CancellationTokenSource();
        var mapStarted = System.Diagnostics.Stopwatch.StartNew();
        var offerFast = CanOfferFastMap && MftReady(root);
        // After 20 seconds a whole-drive walk is going to take minutes: say that the file table can do it in seconds.
        var progress = new Progress<long>(files => DriveMapStatus = Localizer.F("Mapping {0}: {1:N0} files so far...", root, files) +
            (offerFast && mapStarted.Elapsed.TotalSeconds > 20 ? " " + Localizer.F("Next time, {0} reads the whole drive in seconds (one administrator prompt).", FastMapButtonName()) : ""));
        // The map fills in while it is counted: top-level folders grow as their files are found.
        // A snapshot can arrive after the finished map is drawn (progress is posted, not run at once): it is dropped
        // then, or the half-counted tiles would replace, or mix into, the real ones.
        _acceptLiveMap = true;
        var live = new Progress<LiveMap>(snapshot => { if (IsMappingDrive && _acceptLiveMap) LayoutLiveMap(snapshot); });

        try
        {
            // Running as administrator already: read the drive's file table, in seconds. Anyone
            // else gets the folder walk, which needs no rights; it never waits on a prompt.
            // The map keeps every file it lists too (no extra reads), so search and file types answer at once.
            ReleaseFileIndex("a new map was started");
            var mft = IsElevated() && MftReady(root) ? await TryMftAsync(root) : null;
            FolderTree tree;
            if (mft is not null)
            {
                tree = mft.Tree;
                KeepFileIndex(mft.Files);
            }
            else
            {
                var files = new DevStorage.Core.Analysis.FileIndex.Builder(root, "walk");
                tree = await FolderTreeBuilder.BuildAsync(root, progress, live, files, _mapCts.Token);
                KeepFileIndex(files.Build());
            }
            ShowMap(tree);
        }
        catch (OperationCanceledException)
        {
            DriveMapStatus = Localizer.T("Mapping stopped.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Error("Drive map failed", ex);
            DriveMapStatus = Localizer.F("The drive could not be mapped: {0}", ex.Message);
        }
        finally
        {
            EndMapping();
        }
    }

    /// <summary>Shows a finished map, saves it so the next opening is instant, and says what it holds.</summary>
    private void ShowMap(FolderTree tree, string? note = null)
    {
        _acceptLiveMap = false;
        {
            SaveMapForNextTime(tree);
            RememberMap(tree.Root);
            DriveTrail.Clear();
            OpenFolder(tree.Root);
            HasDriveMap = true;

            DriveMapStatus = Localizer.F("{0} in {1:N0} files and {2:N0} folders, mapped in {3:F1} s. Nothing was changed.",
                                 LocationRowViewModel.FormatSize(tree.Root.Bytes), tree.Root.FileCount, tree.FolderCount, tree.Elapsed.TotalSeconds)
                             + (tree.DeniedCount > 0
                                 ? " " + Localizer.F("{0:N0} system folders need admin rights to read and are not counted.", tree.DeniedCount)
                                 : "")
                             + " " + (_mapBaseline is { } b
                                 ? Localizer.F("Each folder shows how it changed since the map of {0}.", BaselineDate(b))
                                 : Localizer.T("Map again in a few days to see which folders grew."))
                             + (note is null ? "" : " " + note);
        }
    }

    private bool _acceptLiveMap;

    private void EndMapping()
    {
        _acceptLiveMap = false;
        {
            IsMappingDrive = false;
            _mapCts?.Dispose();
            _mapCts = null;
            if (_showingLiveMap)
            {
                _showingLiveMap = false;
                OnPropertyChanged(nameof(ShowDriveMapIntro));
                if (!HasDriveMap) DriveTiles.Clear();   // stopped or failed: no half-counted map is left showing
            }
        }
    }

    /// <summary>
    /// Draws what has been counted so far. These tiles cannot be opened yet: their sizes are still
    /// growing, and each becomes a real folder tile when the map is finished.
    /// </summary>
    private void LayoutLiveMap(LiveMap snapshot)
    {
        if (_driveMapSize.Width <= 0 || _driveMapSize.Height <= 0) return;
        var items = snapshot.Folders.Take(60).Select(f => (Id: f.Name, Weight: f.Bytes)).ToList();
        if (snapshot.OwnFilesBytes > 0) items.Add(("\0files", snapshot.OwnFilesBytes));
        if (items.Count == 0) return;

        if (!_showingLiveMap)
        {
            _showingLiveMap = true;
            OnPropertyChanged(nameof(ShowDriveMapIntro));
        }

        var sizes = items.ToDictionary(i => i.Id, i => i.Weight);
        const double gap = 2;
        var index = 0;
        DriveTiles.Clear();
        foreach (var tile in Treemap.Layout(items, _driveMapSize.Width, _driveMapSize.Height))
        {
            var files = tile.Id == "\0files";
            DriveTiles.Add(new DriveTileViewModel
            {
                Folder = null,
                Name = files ? Localizer.T("Files in this folder") : tile.Id,
                Size = LocationRowViewModel.FormatSize(sizes[tile.Id]),
                Share = sizes.Values.Sum() is > 0 and var all ? (double)sizes[tile.Id] / all : 0,
                X = tile.X,
                Y = tile.Y,
                Width = Math.Max(1, tile.Width - gap),
                Height = Math.Max(1, tile.Height - gap),
                Colour = files ? FilesHereColour : DriveColours[index++ % DriveColours.Length]
            });
        }
    }

    [RelayCommand]
    private void StopMapping() => _mapCts?.Cancel();

    /// <summary>Opens a folder in the map (from a tile, a list row or the trail).</summary>
    [RelayCommand]
    private void OpenMapFolder(FolderNode? folder)
    {
        if (folder is null) return;
        if (folder.Children.Count == 0 && folder != DriveTrail.FirstOrDefault()) return;   // nothing inside to show
        OpenFolder(folder);
    }

    [RelayCommand]
    private void MapUp()
    {
        if (_openFolder?.Parent is { } parent) OpenFolder(parent);
    }

    /// <summary>Shows the open folder in File Explorer.</summary>
    [RelayCommand]
    private void ShowMapFolderInExplorer()
    {
        var path = _openFolder?.FullPath;
        if (path is null) return;
        if (!Directory.Exists(path)) { StatusText = Localizer.F("{0} is no longer there. Map again to see the drive as it is now.", path); return; }
        if (!StartProgram("explorer.exe", ExplorerArgument(path))) StatusText = Localizer.F("Could not open {0}.", path);
    }

    /// <summary>
    /// The path as File Explorer reads it. A path ending in a backslash cannot simply be quoted: in "C:\" the
    /// backslash escapes the closing quote, and Explorer opens Documents instead of the drive. So the trailing
    /// backslash goes (a drive root keeps it, unquoted: a root has no spaces), and the rest is quoted for spaces.
    /// With <paramref name="select"/> the item is selected in its parent folder.
    /// </summary>
    public static string ExplorerArgument(string path, bool select = false)
    {
        var trimmed = path.TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";   // C:\ : nothing to select it in
        return select ? $"/select,\"{trimmed}\"" : $"\"{trimmed}\"";
    }

    /// <summary>Called by the window when the map area changes size.</summary>
    public void SetDriveMapSize(double width, double height)
    {
        if (Math.Abs(width - _driveMapSize.Width) < 1 && Math.Abs(height - _driveMapSize.Height) < 1) return;
        _driveMapSize = (width, height);
        LayoutDriveMap();
    }

    private void OpenFolder(FolderNode folder)
    {
        _openFolder = folder;

        DriveTrail.Clear();
        for (var n = folder; n is not null; n = n.Parent) DriveTrail.Insert(0, n);

        DriveMapFolderTitle = $"{folder.FullPath}  ·  {LocationRowViewModel.FormatSize(folder.Bytes)}";
        ExplainFolder(folder);
        OnPropertyChanged(nameof(CanMoveOpenFolder));
        MoveFolderToDriveCommand.NotifyCanExecuteChanged();

        DriveRows.Clear();
        // Every subfolder, however many: the list builds only the rows on screen,
        // and a small folder deep in node_modules must still be reachable.
        foreach (var child in folder.Children)
        {
            var share = folder.Bytes > 0 ? child.Bytes * 100.0 / folder.Bytes : 0;
            var growth = GrowthText(child);
            DriveRows.Add(new DriveRowViewModel(child, child.Name, LocationRowViewModel.FormatSize(child.Bytes), share,
                Localizer.F("{0:F0}% · {1:N0} files", share, child.FileCount) + (child.Denied ? " · " + Localizer.T("needs admin to read") : "")
                + (growth.Length > 0 ? " · " + growth : "")));
        }

        LayoutDriveMap();
    }

    private void LayoutDriveMap()
    {
        DriveTiles.Clear();
        var folder = _openFolder;
        if (folder is null || _driveMapSize.Width <= 0 || _driveMapSize.Height <= 0 || folder.Bytes <= 0) return;

        // The biggest folders, plus the files sitting directly in this folder as
        // one tile, so the tiles add up to the whole folder.
        var items = folder.Children.Where(c => c.Bytes > 0).Take(60)
            .Select(c => (Id: c.Name, Weight: c.Bytes, Node: (FolderNode?)c)).ToList();
        if (folder.OwnFilesBytes > 0) items.Add(("\0files", folder.OwnFilesBytes, null));

        var byId = items.ToDictionary(i => i.Id, i => i.Node);
        const double gap = 2;

        foreach (var tile in Treemap.Layout(items.Select(i => (i.Id, i.Weight)), _driveMapSize.Width, _driveMapSize.Height))
        {
            var node = byId[tile.Id];
            DriveTiles.Add(new DriveTileViewModel
            {
                Folder = node,
                Name = node?.Name ?? Localizer.T("Files in this folder"),
                Size = LocationRowViewModel.FormatSize(node?.Bytes ?? folder.OwnFilesBytes),
                Share = folder.Bytes > 0 ? (double)(node?.Bytes ?? folder.OwnFilesBytes) / folder.Bytes : 0,
                X = tile.X,
                Y = tile.Y,
                Width = Math.Max(1, tile.Width - gap),
                Height = Math.Max(1, tile.Height - gap),
                Colour = node is null ? FilesHereColour
                    : ShowGrowth && _mapBaseline is not null ? GrowthColour(node)
                    : KindColour(DevStorage.Core.Analysis.Replaceability.MostlyOf(node, MapRules()))
            });
        }
    }
}

public sealed partial class MainViewModel
{
    private static string BaselineDate(DevStorage.Core.History.MapSnapshot b) =>
        b.TakenUtc.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Keeps this map for next time, after taking the earlier one to compare with.</summary>
    private void RememberMap(FolderNode root)
    {
        _mapRoot = root;
        try
        {
            _mapBaseline = DevStorage.Core.History.MapHistory.Baseline(MapHistoryFolder, root.FullPath, UtcNow());
            DevStorage.Core.History.MapHistory.Save(MapHistoryFolder, DevStorage.Core.History.MapHistory.Take(root, UtcNow()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Comparing is an extra; the map itself must still show.
            AppLog.Warn($"Map history skipped: {ex.Message}");
        }
        CanShowGrowth = _mapBaseline is not null;
        if (!CanShowGrowth) ShowGrowth = false;
    }

    /// <summary>"+3.2 GB since 24/09/2026", or nothing when there is nothing honest to say.</summary>
    private string GrowthText(FolderNode folder)
    {
        if (_mapBaseline is not { } b || _mapRoot is null) return "";
        var change = DevStorage.Core.History.MapHistory.Change(b, _mapRoot, folder);
        var date = BaselineDate(b);
        return change.Kind switch
        {
            DevStorage.Core.History.ChangeKind.Measured when Math.Abs(change.Delta) < 1024 * 1024 => Localizer.F("about the same since {0}", date),
            DevStorage.Core.History.ChangeKind.Measured when change.Delta > 0 => Localizer.F("+{0} since {1}", LocationRowViewModel.FormatSize(change.Delta), date),
            DevStorage.Core.History.ChangeKind.Measured => Localizer.F("−{0} since {1}", LocationRowViewModel.FormatSize(-change.Delta), date),
            DevStorage.Core.History.ChangeKind.WasSmall when folder.Bytes >= DevStorage.Core.History.MapHistory.MinimumBytes =>
                Localizer.F("new or under 50 MB on {0}", date),
            _ => ""
        };
    }

    /// <summary>Warm for growth (stronger for more), green for shrinking, grey for no change or unknown.</summary>
    private string GrowthColour(FolderNode folder)
    {
        var change = DevStorage.Core.History.MapHistory.Change(_mapBaseline!, _mapRoot!, folder);
        const long gb = 1024L * 1024 * 1024;
        return change.Kind switch
        {
            DevStorage.Core.History.ChangeKind.Measured when change.Delta >= gb => "#FFE68A8A",
            DevStorage.Core.History.ChangeKind.Measured when change.Delta >= 50L * 1024 * 1024 => "#FFE3B25C",
            DevStorage.Core.History.ChangeKind.Measured when change.Delta <= -50L * 1024 * 1024 => "#FF5CC98A",
            DevStorage.Core.History.ChangeKind.WasSmall when folder.Bytes >= DevStorage.Core.History.MapHistory.MinimumBytes => "#FFE3B25C",
            _ => "#FFA5AEBB"
        };
    }
}

public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _hasFolderAbout;
    [ObservableProperty] private string _folderAboutTitle = "";
    [ObservableProperty] private string _folderAboutText = "";
    [ObservableProperty] private string _folderVerdictText = "";
    [ObservableProperty] private string _folderVerdictColour = "#FFA5AEBB";

    [ObservableProperty] private bool _canGuessFolder;
    [ObservableProperty] private bool _hasFolderGuess;
    [ObservableProperty] private string _folderGuessText = "";
    private string? _guessFolder;
    private string? _localModel;
    private bool _localModelChecked;

    /// <summary>Replaceable for tests: the model the person runs with Ollama, or null.</summary>
    public Func<Task<string?>> FindLocalModel { get; init; } = () => DevStorage.Core.Analysis.LocalModelGuess.ModelAsync();
    public Func<string, string, Task<string?>> AskLocalModel { get; init; } = (folder, model) => DevStorage.Core.Analysis.LocalModelGuess.GuessAsync(folder, model);

    /// <summary>Offers the guess only when Ollama answers on this PC with a model (asked once).</summary>
    private async Task OfferGuessAsync()
    {
        if (!_localModelChecked) { _localModel = await FindLocalModel(); _localModelChecked = true; }
        CanGuessFolder = _localModel is not null && _guessFolder is not null;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task GuessFolderAsync()
    {
        if (_guessFolder is not { } folder || _localModel is not { } model) return;
        FolderGuessText = Localizer.F("Asking {0}...", model);
        HasFolderGuess = true;
        var answer = await AskLocalModel(folder, model);
        if (_guessFolder != folder) return;   // another folder was opened meanwhile
        FolderGuessText = answer is null
            ? Localizer.T("Your local model did not answer.")
            : Localizer.F("A guess from your local model ({0}): {1}", model, answer) + " " + Localizer.T("Sparewise does not offer to clear a folder because of a guess.");
    }

    /// <summary>Resolves the known locations' paths; a fake environment in tests.</summary>
    public DevStorage.Core.Locations.IPathResolver FolderPathResolver { get; init; } = new DevStorage.Core.Locations.PathResolver();

    /// <summary>"What is this folder?" for the open folder, when the app knows; nothing rather than a guess.</summary>
    private void ExplainFolder(FolderNode folder)
    {
        var e = DevStorage.Core.Locations.FolderGuide.Explain(folder.FullPath, Locations, FolderPathResolver, Localizer.F);
        HasFolderAbout = e is not null;
        _guessFolder = e is null ? folder.FullPath : null;
        HasFolderGuess = false;
        FolderGuessText = "";
        CanGuessFolder = false;
        if (e is null) { OfferGuessAsync().Forget("Folder guess"); return; }
        FolderAboutTitle = e.Title;
        FolderAboutText = e.What;
        (FolderVerdictText, FolderVerdictColour) = e.Verdict switch
        {
            DevStorage.Core.Locations.FolderVerdict.SafeToClear => (Localizer.T("Rebuilds itself"), "#FF5CC98A"),
            DevStorage.Core.Locations.FolderVerdict.UseItsTool => (Localizer.T("Remove with its tool"), "#FF6AAFEA"),
            DevStorage.Core.Locations.FolderVerdict.Yours => (Localizer.T("Your files"), "#FFE3B25C"),
            _ => (Localizer.T("Leave to Windows"), "#FFE68A8A")
        };
    }
}

/// <summary>One set of identical files found in the open folder.</summary>
public sealed record DuplicateRowViewModel(string Size, string Summary, IReadOnlyList<string> Paths)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Summary;

    /// <summary>Groups whose size means nothing (empty folders and files) carry no size.</summary>
    public string Title => Size.Length > 0 ? $"{Size}  ·  {Summary}" : Summary;
}

/// <summary>
/// Identical files under the folder open in the drive map, the way Czkawka or
/// CleanMyMac find them: same size, then same first and last bytes, then same
/// full content. Hard links are one file and never shown. Read only: each copy
/// can be shown in File Explorer, where the person decides.
/// </summary>
public sealed partial class MainViewModel
{
    public const long FolderDuplicateMinimumBytes = 1024 * 1024;

    public ObservableCollection<DuplicateRowViewModel> DuplicateRows { get; } = [];

    [ObservableProperty] private string _duplicatesHereStatus = "";
    [ObservableProperty] private bool _isFindingDuplicatesHere;

    private bool CanFindDuplicatesHere() => HasDriveMap && !IsFindingDuplicatesHere && !IsMappingDrive;
    partial void OnHasDriveMapChanged(bool value)
    {
        FindDuplicatesHereCommand.NotifyCanExecuteChanged();
        FindLargeFilesHereCommand.NotifyCanExecuteChanged();
        FindSimilarPhotosHereCommand.NotifyCanExecuteChanged();
        FindSimilarVideosHereCommand.NotifyCanExecuteChanged();
        FindLeftoversHereCommand.NotifyCanExecuteChanged();
        RefreshSearchCommands();
    }
    partial void OnIsFindingDuplicatesHereChanged(bool value) => FindDuplicatesHereCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanFindDuplicatesHere))]
    private async Task FindDuplicatesHereAsync()
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsFindingDuplicatesHere = true;
        DuplicateRows.Clear();
        DuplicatesHereStatus = Localizer.F("Looking for identical files in {0}...", folder);
        try
        {
            var sets = await new DevStorage.Core.Analysis.DuplicateFinder(FolderDuplicateMinimumBytes).FindAsync([folder]);
            foreach (var set in sets.Take(200))
                DuplicateRows.Add(new DuplicateRowViewModel(
                    LocationRowViewModel.FormatSize(set.SizeBytes),
                    Localizer.F("{0} copies; keeping one frees {1}", set.Paths.Count, LocationRowViewModel.FormatSize(set.RecoverableBytes)),
                    set.Paths));

            DuplicatesHereStatus = sets.Count == 0
                ? Localizer.T("No identical files of 1 MB or more here. Nothing was changed.")
                : Localizer.N(sets.Count, "{0} set of identical files; keeping one would free {1}. Nothing was changed.",
                    "{0} sets of identical files; keeping one of each would free {1}. Nothing was changed.", LocationRowViewModel.FormatSize(sets.Sum(s => s.RecoverableBytes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Finding duplicates failed", ex);
            DuplicatesHereStatus = Localizer.F("Could not compare the files: {0}", ex.Message);
        }
        finally
        {
            IsFindingDuplicatesHere = false;
        }
    }

    /// <summary>Opens File Explorer with the file selected.</summary>
    [RelayCommand]
    private void ShowFileInExplorer(string? path)
    {
        // A folder is selected in its parent, like a file (empty folders are listed too).
        if (path is null) return;
        if (!(File.Exists(path) || Directory.Exists(path))) { StatusText = Localizer.F("{0} is no longer there. Map again to see the drive as it is now.", path); return; }
        if (!StartProgram("explorer.exe", ExplorerArgument(path, select: true))) StatusText = Localizer.F("Could not open {0}.", path);
    }
}

/// <summary>One large file in the drive map's list.</summary>
public sealed record LargeFileRowViewModel(string Path, string Name, string Size, string Detail)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;
}

/// <summary>
/// The largest files under the open folder, filtered by kind and by how long
/// since they changed, like TreeSize or CleanMyMac's large and old files. Read
/// only: each can be shown in File Explorer, where the person decides.
/// </summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<DevStorage.Core.Analysis.LargeFile> _largeFiles = [];

    public ObservableCollection<LargeFileRowViewModel> LargeFileRows { get; } = [];

    /// <summary>Filter choices, shown translated; index 0 means all.</summary>
    public IReadOnlyList<string> LargeFileKinds { get; } =
    [
        Localizer.T("All kinds"), Localizer.T("Videos"), Localizer.T("Pictures"), Localizer.T("Music"),
        Localizer.T("Archives"), Localizer.T("Disk images"), Localizer.T("Installers"), Localizer.T("Documents"), Localizer.T("Other")
    ];

    public IReadOnlyList<string> LargeFileAges { get; } =
        [Localizer.T("Any age"), Localizer.T("Not changed for 3 months"), Localizer.T("Not changed for 6 months"), Localizer.T("Not changed for a year")];

    [ObservableProperty] private int _largeFileKindIndex;
    [ObservableProperty] private int _largeFileAgeIndex;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLargeFileSearch))]
    private string _largeFilesStatus = "";

    /// <summary>True once Largest files here has been used, so its filters show with its results.</summary>
    public bool HasLargeFileSearch => LargeFilesStatus.Length > 0;
    [ObservableProperty] private bool _isFindingLargeFiles;

    private bool CanFindLargeFiles() => HasDriveMap && !IsFindingLargeFiles && !IsMappingDrive;
    partial void OnIsFindingLargeFilesChanged(bool value) => FindLargeFilesHereCommand.NotifyCanExecuteChanged();
    partial void OnLargeFileKindIndexChanged(int value) => ShowLargeFiles();
    partial void OnLargeFileAgeIndexChanged(int value) => ShowLargeFiles();

    [RelayCommand(CanExecute = nameof(CanFindLargeFiles))]
    private async Task FindLargeFilesHereAsync()
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsFindingLargeFiles = true;
        LargeFilesStatus = Localizer.F("Looking for the largest files in {0}...", folder);
        // From the map's own file list when it has one (about a second); otherwise the disk is read, with a running
        // count so a long walk of a whole drive never looks stuck (owner report 2026-10-16).
        var index = IndexFor(folder);
        var progress = new ClosingProgress(n => LargeFilesStatus = Localizer.F("Looking for the largest files in {0}: {1:N0} files read so far...", folder, n));
        try
        {
            try
            {
                _largeFiles = index is not null
                    ? await DevStorage.Core.Analysis.LargestFiles.FindAsync(index, folder, 500)
                    : await DevStorage.Core.Analysis.LargestFiles.FindAsync(folder, 500, default, progress);
            }
            finally { progress.Close(); }
            ShowLargeFiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Finding large files failed", ex);
            LargeFilesStatus = Localizer.F("Could not list the files: {0}", ex.Message);
        }
        finally
        {
            IsFindingLargeFiles = false;
        }
    }

    private void ShowLargeFiles()
    {
        var now = DateTime.UtcNow;
        var minimumAge = LargeFileAgeIndex switch { 1 => 90, 2 => 180, 3 => 365, _ => 0 };
        var kind = LargeFileKindIndex > 0 ? (DevStorage.Core.Analysis.FileKind?)(LargeFileKindIndex - 1) : null;

        var shown = _largeFiles
            .Where(f => kind is null || f.Kind == kind)
            .Where(f => (now - f.LastWriteUtc).TotalDays >= minimumAge)
            .Take(100)
            .ToList();

        LargeFileRows.Clear();
        foreach (var f in shown)
            LargeFileRows.Add(new LargeFileRowViewModel(f.Path, System.IO.Path.GetFileName(f.Path),
                LocationRowViewModel.FormatSize(f.Bytes),
                Localizer.F("changed {0}", AgeText(now - f.LastWriteUtc)) + " · " + System.IO.Path.GetDirectoryName(f.Path)));

        if (_largeFiles.Count > 0)
            LargeFilesStatus = Localizer.N(shown.Count, "{0} file shown, {1} in total. Nothing was changed.",
                "{0} files shown, {1} in total. Nothing was changed.", LocationRowViewModel.FormatSize(shown.Sum(f => f.Bytes)));
    }

    private static string AgeText(TimeSpan since) => since.TotalDays switch
    {
        < 1 => Localizer.T("today"),
        < 2 => Localizer.T("yesterday"),
        < 30 => Localizer.F("{0} days ago", (int)since.TotalDays),
        < 60 => Localizer.T("a month ago"),
        < 365 => Localizer.N((int)(since.TotalDays / 30), "{0} month ago", "{0} months ago"),
        < 730 => Localizer.T("a year ago"),
        _ => Localizer.N((int)(since.TotalDays / 365), "{0} year ago", "{0} years ago")
    };
}

/// <summary>
/// Photos that look alike under the open folder (burst shots, edits, resized
/// copies), shown in the same list as identical files. A suggestion to compare,
/// never a proof: nothing is removed.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _isFindingSimilarPhotos;

    private bool CanFindSimilarPhotos() => HasDriveMap && !IsFindingSimilarPhotos && !IsMappingDrive;
    partial void OnIsFindingSimilarPhotosChanged(bool value) => FindSimilarPhotosHereCommand.NotifyCanExecuteChanged();
    partial void OnIsFindingSimilarPhotosChanged(bool oldValue, bool newValue) => FindSimilarVideosHereCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanFindSimilarPhotos))]
    private async Task FindSimilarPhotosHereAsync()
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsFindingSimilarPhotos = true;
        DuplicateRows.Clear();
        DuplicatesHereStatus = Localizer.F("Looking for photos that look alike in {0}...", folder);
        try
        {
            var groups = await Task.Run(() =>
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | DevStorage.Core.Scanning.CloudPlaceholder.Attributes
                };
                var hashed = new System.Collections.Concurrent.ConcurrentBag<(string, ulong)>();
                var files = Directory.EnumerateFiles(folder, "*", options).Where(ImageFingerprint.IsPicture).Take(20_000).ToList();
                Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, f =>
                {
                    if (ImageFingerprint.Compute(f) is { } h) hashed.Add((f, h));
                });
                return DevStorage.Core.Analysis.SimilarImages.Group(hashed.ToList());
            });

            foreach (var g in groups.Take(200))
            {
                var bytes = g.Sum(p => new FileInfo(p).Length);
                DuplicateRows.Add(new DuplicateRowViewModel(LocationRowViewModel.FormatSize(bytes),
                    Localizer.F("{0} photos that look alike", g.Count), g));
            }

            DuplicatesHereStatus = groups.Count == 0
                ? Localizer.T("No photos that look alike here. Nothing was changed.")
                : Localizer.N(groups.Count, "{0} group of photos that look alike. Compare them and keep the best; nothing was changed.", "{0} groups of photos that look alike. Compare them and keep the best; nothing was changed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Finding similar photos failed", ex);
            DuplicatesHereStatus = Localizer.F("Could not compare the photos: {0}", ex.Message);
        }
        finally
        {
            IsFindingSimilarPhotos = false;
        }
    }
}

public sealed partial class MainViewModel
{
    /// <summary>
    /// Videos that are copies of one another in the open folder: same length, and alike in the
    /// frame Windows shows for them. Uses Windows' own cached thumbnails, so no video is read or
    /// decoded; videos Windows has no thumbnail for yet are counted and named in the result.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFindSimilarPhotos))]
    private async Task FindSimilarVideosHereAsync()
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsFindingSimilarPhotos = true;
        DuplicateRows.Clear();
        DuplicatesHereStatus = Localizer.F("Looking for videos that are copies of each other in {0}...", folder);
        try
        {
            var (groups, withoutPreview) = await Task.Run(() =>
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | DevStorage.Core.Scanning.CloudPlaceholder.Attributes
                };
                var videos = Directory.EnumerateFiles(folder, "*", options).Where(DevStorage.Core.Analysis.SimilarVideos.IsVideo).Take(20_000).ToList();
                var known = new System.Collections.Concurrent.ConcurrentBag<(string, ulong, double?)>();
                var missing = 0;
                Parallel.ForEach(videos, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, v =>
                {
                    if (VideoFingerprint.FromCachedThumbnail(v) is { } hash) known.Add((v, hash, DevStorage.Core.Analysis.SimilarVideos.Mp4Seconds(v)));
                    else Interlocked.Increment(ref missing);
                });
                return (DevStorage.Core.Analysis.SimilarVideos.Group(known.ToList()), missing);
            });

            foreach (var g in groups.Take(200))
                DuplicateRows.Add(new DuplicateRowViewModel(LocationRowViewModel.FormatSize(g.Sum(p => new FileInfo(p).Length)),
                    Localizer.F("{0} videos that are copies of each other", g.Count), g));

            DuplicatesHereStatus = (groups.Count == 0
                    ? Localizer.T("No videos here are copies of each other. Nothing was changed.")
                    : Localizer.N(groups.Count, "{0} group of videos that are copies. Watch them and keep the best; nothing was changed.",
                        "{0} groups of videos that are copies. Watch them and keep the best; nothing was changed."))
                + (withoutPreview > 0
                    ? " " + Localizer.N(withoutPreview, "{0} video has no Windows preview yet and was not compared; open the folder in File Explorer once and try again.",
                        "{0} videos have no Windows preview yet and were not compared; open the folder in File Explorer once and try again.")
                    : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Finding similar videos failed", ex);
            DuplicatesHereStatus = Localizer.F("Could not compare the videos: {0}", ex.Message);
        }
        finally
        {
            IsFindingSimilarPhotos = false;
        }
    }
}
