using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One kind of file in the open folder: a piece of the bar and a line of the list.</summary>
public sealed record FileTypeRowViewModel(string Name, string Size, string Files, double Share, string Colour)
{
    /// <summary>The bar piece's width, set when the bar is laid out.</summary>
    public double BarWidth { get; init; }

    public string ToolTip => $"{Name}: {Size}, {Files}";

    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => ToolTip;
}

/// <summary>
/// Search and file types over the folder open in the drive map, like WizTree's and TreeSize's
/// filters and "file types" view. Both read folder listings only (no file is opened, so no
/// last-used date changes). Read only: results can be shown in File Explorer; deleting stays in
/// the reviewed flows elsewhere.
/// </summary>
public sealed partial class MainViewModel
{
    public const int SearchResultLimit = 200;

    public ObservableCollection<LargeFileRowViewModel> FoundFileRows { get; } = [];
    public ObservableCollection<FileTypeRowViewModel> FileTypeRows { get; } = [];

    [ObservableProperty] private string _fileSearchText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileSearch))]
    private string _fileSearchStatus = "";
    [ObservableProperty] private bool _isSearchingFiles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileTypes))]
    private string _fileTypesStatus = "";
    [ObservableProperty] private bool _isCountingFileTypes;

    public bool HasFileSearch => FileSearchStatus.Length > 0;
    public bool HasFileTypes => FileTypesStatus.Length > 0;

    /// <summary>Whether Windows keeps last-access dates; replaceable for tests.</summary>
    public Func<bool> AccessDatesTrusted { get; init; } = FileSearch.AccessDatesTrusted;

    private double _typesBarWidth;
    private FileTypeBreakdown? _fileTypes;

    /// <summary>The same list shows file ages instead of kinds after "File ages here".</summary>
    private FileAgeBreakdown? _fileAges;
    private bool _showingAges;

    private bool CanSearchFiles() => HasDriveMap && !IsSearchingFiles && !IsMappingDrive;
    private bool CanCountFileTypes() => HasDriveMap && !IsCountingFileTypes && !IsMappingDrive;
    partial void OnIsSearchingFilesChanged(bool value) { SearchFilesCommand.NotifyCanExecuteChanged(); SearchFromDiskCommand.NotifyCanExecuteChanged(); }
    partial void OnIsCountingFileTypesChanged(bool value) { ShowFileTypesCommand.NotifyCanExecuteChanged(); ShowFileAgesCommand.NotifyCanExecuteChanged(); CountTypesFromDiskCommand.NotifyCanExecuteChanged(); }

    /// <summary>Called from the map's own change notices, so search and types follow the map's state.</summary>
    private void RefreshSearchCommands()
    {
        SearchFilesCommand.NotifyCanExecuteChanged();
        ShowFileTypesCommand.NotifyCanExecuteChanged();
        ShowFileAgesCommand.NotifyCanExecuteChanged();
        SearchFromDiskCommand.NotifyCanExecuteChanged();
        CountTypesFromDiskCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// The file's folder below the searched folder (".\Videos\clips"), so a long profile path is not repeated on every
    /// row; "." for files directly in it. The full path stays in the row for Show in File Explorer.
    /// </summary>
    public static string WhereBelow(string searched, string file)
    {
        var dir = Path.GetDirectoryName(file) ?? "";
        var root = searched.TrimEnd('\\', '/');
        if (!dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return dir;
        var rest = dir[root.Length..].TrimStart('\\', '/');
        return rest.Length == 0 ? "." : "." + Path.DirectorySeparatorChar + rest;
    }

    // ---- The map's file index: search and file types answer from it instead of listing the folder again. ----

    /// <summary>Every file the current map saw (this session's map only); null when there is none or it was let go.</summary>
    private FileIndex? _fileIndex;

    /// <summary>The current map's file index, for tests.</summary>
    public FileIndex? MapFileIndex => _fileIndex;

    /// <summary>The last search came from the map's file index, so it can be repeated from the disk.</summary>
    [ObservableProperty] private bool _canSearchFromDisk;

    /// <summary>The last file types came from the map's file index, so they can be counted again from the disk.</summary>
    [ObservableProperty] private bool _canCountTypesFromDisk;

    /// <summary>Whether memory is short; replaceable for tests. Windows' own "high memory load" mark.</summary>
    public Func<bool> MemoryIsShort { get; init; } = () =>
    {
        var info = GC.GetGCMemoryInfo();
        return info.HighMemoryLoadThresholdBytes > 0 && info.MemoryLoadBytes >= info.HighMemoryLoadThresholdBytes;
    };

    private void KeepFileIndex(FileIndex? index)
    {
        _fileIndex = index;
        if (index is not null && MemoryIsShort()) ReleaseFileIndex("memory is short");
        else if (index is not null) AppLog.Info($"Kept the map's {index.Count:N0} files for search (about {index.ApproximateBytes / (1024 * 1024)} MB, from {index.Source}).");
    }

    /// <summary>Lets the file index go (leaving the drive map, a new map, or memory short); search then lists the folder.</summary>
    public void ReleaseFileIndex(string why = "the drive map was left")
    {
        if (_fileIndex is null) return;
        AppLog.Info($"Let the map's file index go: {why}.");
        _fileIndex = null;
        CanSearchFromDisk = false;
        CanCountTypesFromDisk = false;
    }

    /// <summary>The index when it answers for this folder and memory allows; null means list the folder.</summary>
    private FileIndex? IndexFor(string folder)
    {
        if (_fileIndex is null) return null;
        if (MemoryIsShort()) { ReleaseFileIndex("memory is short"); return null; }
        return _fileIndex.Covers(folder) ? _fileIndex : null;
    }

    private static string FromMapNote(FileIndex index) =>
        Localizer.F("From the map made at {0}.", index.BuiltUtc.ToLocalTime().ToString("t"));

    /// <summary>
    /// Progress shown on the window's thread that stops once closed, so a report still on its way when
    /// the walk ends never writes over the result.
    /// </summary>
    private sealed class ClosingProgress : IProgress<long>
    {
        private readonly object _gate = new();
        private readonly IProgress<long> _inner;
        private bool _closed;

        public ClosingProgress(Action<long> show) =>
            _inner = new Progress<long>(n => { lock (_gate) if (!_closed) show(n); });   // created on the window's thread

        public void Close() { lock (_gate) _closed = true; }

        public void Report(long value) => _inner.Report(value);
    }

    private bool CanSearchFromDiskNow() => CanSearchFiles() && CanSearchFromDisk;
    private bool CanCountTypesFromDiskNow() => CanCountFileTypes() && CanCountTypesFromDisk;
    partial void OnCanSearchFromDiskChanged(bool value) => SearchFromDiskCommand.NotifyCanExecuteChanged();
    partial void OnCanCountTypesFromDiskChanged(bool value) => CountTypesFromDiskCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanSearchFiles))]
    private Task SearchFilesAsync() => RunSearchAsync(fromDisk: false);

    /// <summary>The same search, listing the folder now, for when the map may be older than the files.</summary>
    [RelayCommand(CanExecute = nameof(CanSearchFromDiskNow))]
    private Task SearchFromDiskAsync() => RunSearchAsync(fromDisk: true);

    [RelayCommand(CanExecute = nameof(CanCountFileTypes))]
    private Task ShowFileTypesAsync() { _showingAges = false; return RunFileTypesAsync(fromDisk: false); }

    /// <summary>How much of the open folder was changed recently and how much has sat untouched for years.</summary>
    [RelayCommand(CanExecute = nameof(CanCountFileTypes))]
    private Task ShowFileAgesAsync() { _showingAges = true; return RunFileAgesAsync(fromDisk: false); }

    [RelayCommand(CanExecute = nameof(CanCountTypesFromDiskNow))]
    private Task CountTypesFromDiskAsync() => _showingAges ? RunFileAgesAsync(fromDisk: true) : RunFileTypesAsync(fromDisk: true);

    private async Task RunFileAgesAsync(bool fromDisk)
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsCountingFileTypes = true;
        FileTypesStatus = Localizer.F("Counting file ages in {0}...", folder);
        var index = fromDisk ? null : IndexFor(folder);
        var progress = new ClosingProgress(n => FileTypesStatus = Localizer.F("Counting file ages in {0}: {1:N0} files read so far...", folder, n));
        try
        {
            try
            {
                _fileAges = index is not null
                    ? await FileAges.BreakdownAsync(index, folder, DateTime.UtcNow)
                    : await FileAges.BreakdownAsync(folder, DateTime.UtcNow, progress);
            }
            finally { progress.Close(); }
            CanCountTypesFromDisk = index is not null;
            LayoutFileTypes();
            FileTypesStatus = Localizer.F("When the files in {0} were last changed ({1} in all). Nothing was changed.",
                    folder, LocationRowViewModel.FormatSize(_fileAges.TotalBytes))
                + " " + (index is not null ? FromMapNote(index) : Localizer.T("Read from the disk now."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Counting file ages failed", ex);
            FileTypesStatus = Localizer.F("Could not list the files: {0}", ex.Message);
        }
        finally
        {
            IsCountingFileTypes = false;
        }
    }

    public static string FileAgeName(FileAge age) => age switch
    {
        FileAge.UnderMonth => Localizer.T("Changed in the last month"),
        FileAge.UnderSixMonths => Localizer.T("1 to 6 months ago"),
        FileAge.UnderYear => Localizer.T("6 to 12 months ago"),
        FileAge.UnderThreeYears => Localizer.T("1 to 3 years ago"),
        _ => Localizer.T("More than 3 years ago")
    };

    private async Task RunSearchAsync(bool fromDisk)
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        FileQuery query;
        try
        {
            query = FileQuery.Parse(FileSearchText);
        }
        catch (FormatException ex)
        {
            FoundFileRows.Clear();
            FileSearchStatus = Localizer.F("The search could not be read: {0}", ex.Message);
            return;
        }
        if (query.IsEmpty)
        {
            FoundFileRows.Clear();
            FileSearchStatus = Localizer.T("Type words or filters, for example: type:video >1GB unused:6mo");
            return;
        }

        IsSearchingFiles = true;
        FileSearchStatus = Localizer.F("Searching {0}...", folder);
        var index = fromDisk ? null : IndexFor(folder);
        var progress = new ClosingProgress(n => FileSearchStatus = Localizer.F("Searching {0}: {1:N0} files read so far...", folder, n));
        try
        {
            FileSearchResult result;
            try
            {
                result = index is not null
                    ? await FileSearch.FindAsync(index, folder, query, SearchResultLimit, AccessDatesTrusted())
                    : await FileSearch.FindAsync(folder, query, SearchResultLimit, AccessDatesTrusted(), progress);
            }
            finally { progress.Close(); }
            CanSearchFromDisk = index is not null;
            var matches = (int)Math.Min(result.MatchCount, int.MaxValue);
            var now = DateTime.UtcNow;
            FoundFileRows.Clear();
            foreach (var f in result.Files)
                FoundFileRows.Add(new LargeFileRowViewModel(f.Path, Path.GetFileName(f.Path), LocationRowViewModel.FormatSize(f.Bytes),
                    Localizer.F("changed {0}", AgeText(now - f.LastWriteUtc)) + " · " + WhereBelow(folder, f.Path)));

            FileSearchStatus = result.MatchCount == 0
                ? Localizer.T("No file here matches. Nothing was changed.")
                : Localizer.N(matches,"{0} file matches, {1} in all. Nothing was changed.",
                      "{0} files match, {1} in all. Nothing was changed.", LocationRowViewModel.FormatSize(result.MatchBytes))
                  + (result.MatchCount > result.Files.Count ? " " + Localizer.F("The largest {0} are listed.", result.Files.Count) : "");
            FileSearchStatus += " " + (index is not null ? FromMapNote(index) : Localizer.T("Read from the disk now."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("File search failed", ex);
            FileSearchStatus = Localizer.F("Could not list the files: {0}", ex.Message);
        }
        finally
        {
            IsSearchingFiles = false;
        }
    }

    private async Task RunFileTypesAsync(bool fromDisk)
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsCountingFileTypes = true;
        FileTypesStatus = Localizer.F("Counting file types in {0}...", folder);
        var index = fromDisk ? null : IndexFor(folder);
        var progress = new ClosingProgress(n => FileTypesStatus = Localizer.F("Counting file types in {0}: {1:N0} files read so far...", folder, n));
        try
        {
            try
            {
                _fileTypes = index is not null
                    ? await FileTypes.BreakdownAsync(index, folder)
                    : await FileTypes.BreakdownAsync(folder, progress);
            }
            finally { progress.Close(); }
            CanCountTypesFromDisk = index is not null;
            LayoutFileTypes();
            var fileCount = (int)Math.Min(_fileTypes.TotalCount, int.MaxValue);
            FileTypesStatus = Localizer.N(fileCount,"File types in {1}: {0} file, {2}. Nothing was changed.",
                "File types in {1}: {0} files, {2}. Nothing was changed.", folder, LocationRowViewModel.FormatSize(_fileTypes.TotalBytes))
                + " " + (index is not null ? FromMapNote(index) : Localizer.T("Read from the disk now."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Counting file types failed", ex);
            FileTypesStatus = Localizer.F("Could not list the files: {0}", ex.Message);
        }
        finally
        {
            IsCountingFileTypes = false;
        }
    }

    /// <summary>Called by the window when the bar's width changes.</summary>
    public void SetFileTypesBarWidth(double width)
    {
        if (Math.Abs(width - _typesBarWidth) < 1) return;
        _typesBarWidth = width;
        LayoutFileTypes();
    }

    public static string FileTypeName(FileType type) => type switch
    {
        FileType.Video => Localizer.T("Videos"),
        FileType.Picture => Localizer.T("Pictures"),
        FileType.Music => Localizer.T("Music"),
        FileType.Archive => Localizer.T("Archives"),
        FileType.Installer => Localizer.T("Installers"),
        FileType.DiskImage => Localizer.T("Disk images"),
        FileType.AiModel => Localizer.T("AI models"),
        FileType.CodeBuild => Localizer.T("Code and build output"),
        FileType.Document => Localizer.T("Documents"),
        FileType.WindowsPrograms => Localizer.T("Windows and programs"),
        _ => Localizer.T("Other")
    };

    /// <summary>One existing tile colour per kind (no new colours): the map's palette, amber for documents, grey for other.</summary>
    private static string TypeColour(FileType type) => type switch
    {
        FileType.Document => OnlyHereColour,
        FileType.WindowsPrograms => KindColour(DevStorage.Core.Analysis.Comeback.Windows),
        FileType.Other => FilesHereColour,
        _ => DriveColours[(int)type]
    };

    private void LayoutFileTypes()
    {
        FileTypeRows.Clear();
        if (_showingAges)
        {
            if (_fileAges is not { } ages) return;
            var all = Math.Max(1, ages.TotalBytes);
            // The map's own tile colours, one per span, so the page keeps its look.
            foreach (var a in ages.Ages.Where(a => a.Count > 0))
            {
                var share = (double)a.Bytes / all;
                var count = (int)Math.Min(a.Count, int.MaxValue);
                FileTypeRows.Add(new FileTypeRowViewModel(FileAgeName(a.Age), LocationRowViewModel.FormatSize(a.Bytes),
                    Localizer.N(count, "{0} file", "{0} files"), share, DriveColours[(int)a.Age % DriveColours.Length])
                {
                    BarWidth = Math.Max(0, _typesBarWidth * share)
                });
            }
            return;
        }
        if (_fileTypes is not { } b) return;
        var total = Math.Max(1, b.TotalBytes);
        // The map's own tile colours, one per kind, so the page keeps its look.
        foreach (var t in b.Types.Where(t => t.Count > 0))
        {
            var share = (double)t.Bytes / total;
            var count = (int)Math.Min(t.Count, int.MaxValue);
            FileTypeRows.Add(new FileTypeRowViewModel(FileTypeName(t.Type), LocationRowViewModel.FormatSize(t.Bytes),
                Localizer.N(count, "{0} file", "{0} files"), share, TypeColour(t.Type))
            {
                BarWidth = Math.Max(0, _typesBarWidth * share)
            });
        }
    }
}
