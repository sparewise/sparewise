using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>One part of the "Can it come back?" picture.</summary>
public sealed record ComebackPartViewModel(Comeback Kind, string Label, string Size, string Sentence, string Colour,
    double Share, string ActionLabel)
{
    /// <summary>What a screen reader says for this part.</summary>
    public override string ToString() => Label + ", " + Size;
}

/// <summary>
/// "Can it come back?" on Home: the system drive in four parts (rebuilds itself,
/// can be downloaded again, Windows itself, exists only here), from the drive
/// map's folder tree (Replaceability). Read only. Each part leads to the place to
/// act; the "only here" part is the one nothing in this app ever removes.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The drive to picture; the system drive unless a test sets a folder.</summary>
    public string ComebackDrive { get; init; } =
        Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? @"C:\";

    public ObservableCollection<ComebackPartViewModel> ComebackParts { get; } = [];

    /// <summary>The person's own folders; generated ones in tests.</summary>
    public Func<IReadOnlyList<(string Name, string Path)>> PersonalFolders { get; init; } = BackupCheck.PersonalFolders;

    /// <summary>When File History last protected the person's files; never in tests unless set.</summary>
    public Func<DateTime?> FileHistoryLastBackup { get; init; } = BackupCheck.FileHistoryLastBackup;

    /// <summary>What the backup check found, in plain sentences.</summary>
    [ObservableProperty] private string _backupStatus = "";

    /// <summary>Bytes of the person's own folders with no backup the app can see; null until the drive is checked.</summary>
    private long? _unbackedBytes;

    /// <summary>Windows Update's own install history (its event log); replaced in tests.</summary>
    public Func<IReadOnlyList<UpdateHistoryEntry>> UpdateHistory { get; init; } = () => UpdateRoom.ReadHistory();

    /// <summary>An update that failed because the drive was full, with the room it still needs; null when none.</summary>
    private UpdateRoomNeed? _updateRoom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsComebackCheck), nameof(ComebackSummaryText))]
    private bool _hasComeback;

    /// <summary>Home's summary card offers the check itself until it has run, instead of an empty card.</summary>
    public bool NeedsComebackCheck => !HasComeback;

    public string ComebackSummaryText => HasComeback || ComebackStatus.Length > 0
        ? ComebackStatus
        : Localizer.T("Not checked yet. It takes a few seconds and changes nothing.");

    partial void OnComebackStatusChanged(string value) => OnPropertyChanged(nameof(ComebackSummaryText));

    // The four widths of the bar, as shares of the drive.
    [ObservableProperty] private System.Windows.GridLength _barRebuilds = new(0, System.Windows.GridUnitType.Star);
    [ObservableProperty] private System.Windows.GridLength _barDownloadable = new(0, System.Windows.GridUnitType.Star);
    [ObservableProperty] private System.Windows.GridLength _barWindows = new(0, System.Windows.GridUnitType.Star);
    [ObservableProperty] private System.Windows.GridLength _barOnlyHere = new(0, System.Windows.GridUnitType.Star);
    [ObservableProperty] private string _comebackStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckComebackCommand))]
    private bool _isCheckingComeback;

    private bool CanCheckComeback() => !IsCheckingComeback && !IsMappingDrive;

    [RelayCommand(CanExecute = nameof(CanCheckComeback))]
    private async Task CheckComebackAsync()
    {
        IsCheckingComeback = true;
        try
        {
            // The drive map's tree when it already holds this drive; else a saved map under a day old; else map it now
            // (and keep that map, so the next check and the drive map open at once).
            FolderNode root;
            if (_mapRoot is { } mapped && SameFolder(mapped.FullPath, ComebackDrive)) root = mapped;
            else if (await Task.Run(() => FolderTreeFile.LoadRecent(ComebackDrive, TimeSpan.FromDays(1), MapHistoryFolder)) is { } recent) root = recent.Tree.Root;
            else
            {
                var tree = await FolderTreeBuilder.BuildAsync(ComebackDrive,
                    new Progress<long>(files => ComebackStatus = Localizer.F("Mapping {0}: {1:N0} files so far...", ComebackDrive, files)));
                SaveMapForNextTime(tree);
                root = tree.Root;
            }

            ComebackStatus = Localizer.T("Checking what can come back...");
            var apps = await ListInstalledApps(CancellationToken.None);
            var result = await Task.Run(() =>
            {
                var known = Locations
                    .Select(l => (Path: FolderPathResolver.Resolve(l.PathTemplate), Kind: Replaceability.KindOf(l)))
                    .Where(l => l.Path is not null)
                    .Select(l => (l.Path!, l.Kind));
                var installs = apps.Select(a => a.InstallLocation).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!);
                var downloads = DownloadsProvenance.Analyse(DownloadsFolder ?? DownloadsProvenance.DefaultFolder, 1024 * 1024).Files
                    .Where(f => f.LooksLikeInstaller && f.SourceUrl is not null)
                    .Select(f => (f.Path, f.Bytes));
                return Replaceability.Measure(root, Replaceability.RulesFor(ComebackDrive, known, installs), downloads);
            });

            ShowComeback(result);
            ShowBackups(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Error("Can it come back failed", ex);
            ComebackStatus = Localizer.F("The drive could not be checked: {0}", ex.Message);
        }
        finally
        {
            IsCheckingComeback = false;
        }
    }

    private void ShowComeback(ReplaceabilityResult r)
    {
        double total = Math.Max(1, r.Total);
        ComebackPartViewModel Part(Comeback kind, string label, string sentence, string colour, string action) =>
            new(kind, label, LocationRowViewModel.FormatSize(r.Of(kind)), sentence, colour, r.Of(kind) / total, action);

        ComebackParts.Clear();
        // The app clears only the caches it knows; temp folders and browser or project caches are cleared by Windows or each tool.
        var clearable = Rows.Where(row => row.CanDelete).Sum(row => row.SizeBytes);
        ComebackParts.Add(Part(Comeback.Rebuilds, Localizer.T("Rebuilds itself"),
            clearable > 0 && clearable < r.Of(Comeback.Rebuilds)
                ? Localizer.F("Caches and temporary files that come back by themselves. {0} of it can be cleared here; Windows and each tool clear the rest.", LocationRowViewModel.FormatSize(clearable))
                : Localizer.T("Caches and temporary files. They come back by themselves when needed."), "#FF5CC98A", Localizer.T("See caches")));
        ComebackParts.Add(Part(Comeback.Downloadable, Localizer.T("Can be downloaded again"),
            Localizer.T("Programs, games and AI models you could install or download again."), "#FF6AAFEA", Localizer.T("See apps")));
        ComebackParts.Add(Part(Comeback.Windows, Localizer.T("Windows itself"),
            Localizer.T("Windows and its own files. Windows' own tools reduce what can go."), "#FFA5AEBB", Localizer.T("See Windows extras")));
        ComebackParts.Add(Part(Comeback.OnlyHere, Localizer.T("Exists only here"),
            Localizer.T("Your files and app data not known to be anywhere else. Nothing here is removed by this app; keep a backup of what matters."), OnlyHereColour, Localizer.T("See where")));

        System.Windows.GridLength Star(Comeback k) => new(r.Of(k) / total, System.Windows.GridUnitType.Star);
        BarRebuilds = Star(Comeback.Rebuilds);
        BarDownloadable = Star(Comeback.Downloadable);
        BarWindows = Star(Comeback.Windows);
        BarOnlyHere = Star(Comeback.OnlyHere);
        HasComeback = true;
        ComebackStatus = Localizer.F("{0} of {1} can come back by itself or be downloaded again. Nothing was changed.",
            LocationRowViewModel.FormatSize(r.Of(Comeback.Rebuilds) + r.Of(Comeback.Downloadable)), LocationRowViewModel.FormatSize(r.Total));
    }

    private void ShowBackups(FolderNode root)
    {
        var folders = BackupCheck.Check(PersonalFolders(), OneDriveRoots(), FileHistoryLastBackup(), DateTime.UtcNow);
        long? SizeOf(string path) => Find(root, path)?.Bytes;
        string Named(FolderBackup f) => SizeOf(f.Path) is { } b
            ? Localizer.F("{0} ({1})", FolderLabel(f.Name), LocationRowViewModel.FormatSize(b))
            : FolderLabel(f.Name);

        var lines = new List<string>();
        var none = folders.Where(f => f.Kind == BackupKind.NoneSeen).ToList();
        _unbackedBytes = none.Sum(f => SizeOf(f.Path) ?? 0);
        _updateRoom = ReadSystemDrive() is { } drive ? UpdateRoom.Check(UpdateHistory(), drive.FreeBytes, DateTime.UtcNow) : null;
        if (none.Count > 0)
            lines.Add(Localizer.F("No backup the app can see: {0}.", string.Join(", ", none.Select(Named))));
        var onedrive = folders.Where(f => f.Kind == BackupKind.OneDrive).ToList();
        if (onedrive.Count > 0)
            lines.Add(Localizer.F("Backed up by OneDrive: {0}.", string.Join(", ", onedrive.Select(Named))));
        var history = folders.Where(f => f.Kind == BackupKind.FileHistory).ToList();
        if (history.Count > 0)
            lines.Add(Localizer.F("Backed up by File History on {0}: {1}.",
                history[0].LastBackupUtc!.Value.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture),
                string.Join(", ", history.Select(Named))));
        BackupStatus = string.Join(" ", lines);
        BuildDashboard();
    }

    private static string FolderLabel(string name) => name switch
    {
        "Desktop" => Localizer.T("Desktop"),
        "Documents" => Localizer.T("Documents"),
        "Pictures" => Localizer.T("Pictures"),
        "Videos" => Localizer.T("Videos"),
        "Music" => Localizer.T("Music"),
        _ => name
    };

    /// <summary>The folder at this path in the tree, if it is on this drive.</summary>
    private static FolderNode? Find(FolderNode root, string path)
    {
        char[] separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
        var rootPath = root.FullPath.TrimEnd(separators);
        var full = path.TrimEnd(separators);
        if (!full.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)) return null;
        var node = root;
        foreach (var part in full[rootPath.Length..].Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (node is null) return null;
        }
        return node;
    }

    /// <summary>Opens the place to act on one part.</summary>
    [RelayCommand]
    private void OpenComebackPart(ComebackPartViewModel? part)
    {
        if (part is null) return;
        Navigate(part.Kind switch
        {
            Comeback.Rebuilds => AppSection.Overview,
            Comeback.Downloadable => AppSection.Apps,
            Comeback.Windows => AppSection.WindowsExtras,
            _ => AppSection.DriveMap
        });
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
