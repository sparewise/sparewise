using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Empty folders and leftovers in the open folder: unfinished downloads, Office lock files
/// left after a crash, old .tmp files and empty files. All shown, each can be opened in File
/// Explorer. Only empty folders can be removed from here, to the Recycle Bin, after a
/// confirmation, and each is checked again right before: one that gained a file is left.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<DuplicateRowViewModel> TidyGroups { get; } = [];

    [ObservableProperty] private string _tidyStatus = "";
    [ObservableProperty] private bool _isFindingTidy;
    [ObservableProperty] private bool _hasEmptyFolders;

    private IReadOnlyList<string> _emptyFolders = [];

    /// <summary>Where removed empty folders go. Replaceable for tests.</summary>
    public IRecycler LeftoverRecycler { get; init; } = new Recycler();

    /// <summary>Places never looked into; null for Windows, programs and app data. Replaceable for tests.</summary>
    public IReadOnlyList<string>? TidyProtectedRoots { get; init; }

    private bool CanFindLeftovers() => HasDriveMap && !IsFindingTidy && !IsMappingDrive;
    partial void OnIsFindingTidyChanged(bool value) => FindLeftoversHereCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanFindLeftovers))]
    private async Task FindLeftoversHereAsync()
    {
        var folder = _openFolder?.FullPath;
        if (folder is null) return;

        IsFindingTidy = true;
        TidyGroups.Clear();
        HasEmptyFolders = false;
        TidyStatus = Localizer.F("Looking for empty folders and leftovers in {0}...", folder);
        try
        {
            var found = await Leftovers.FindAsync(folder, DateTime.UtcNow, TidyProtectedRoots);
            (LeftoverKind Kind, Func<int, string> Label)[] groups =
            [
                (LeftoverKind.EmptyFolder, n => Localizer.N(n, "{0} empty folder", "{0} empty folders")),
                (LeftoverKind.UnfinishedDownload, n => Localizer.N(n, "{0} download that never finished", "{0} downloads that never finished")),
                (LeftoverKind.OfficeLockFile, n => Localizer.N(n, "{0} Office lock file left after a crash", "{0} Office lock files left after a crash")),
                (LeftoverKind.OldTemporaryFile, n => Localizer.N(n, "{0} old temporary file", "{0} old temporary files")),
                (LeftoverKind.EmptyFile, n => Localizer.N(n, "{0} empty file (some programs keep these on purpose)", "{0} empty files (some programs keep these on purpose)"))
            ];
            foreach (var (kind, label) in groups)
            {
                var items = found.Where(f => f.Kind == kind).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
                if (items.Count == 0) continue;
                TidyGroups.Add(new DuplicateRowViewModel(
                    kind is LeftoverKind.EmptyFolder or LeftoverKind.EmptyFile ? "" : LocationRowViewModel.FormatSize(items.Sum(i => i.Bytes)),
                    label(items.Count),
                    items.Take(200).Select(i => i.Path).ToList()));
            }

            _emptyFolders = found.Where(f => f.Kind == LeftoverKind.EmptyFolder).Select(f => f.Path).ToList();
            HasEmptyFolders = _emptyFolders.Count > 0;
            TidyStatus = found.Count == 0
                ? Localizer.T("No empty folders or leftovers here. Nothing was changed.")
                : Localizer.T("Look them over; each can be shown in File Explorer. Nothing was changed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Finding leftovers failed", ex);
            TidyStatus = Localizer.F("Could not look through the folder: {0}", ex.Message);
        }
        finally
        {
            IsFindingTidy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveEmptyFoldersAsync()
    {
        if (_emptyFolders.Count == 0) return;

        var confirmed = _confirmation.Confirm(
            Localizer.T("Move empty folders to the Recycle Bin"),
            Localizer.N(_emptyFolders.Count,
                "Move {0} empty folder to the Recycle Bin? It holds no files. Each is checked again first, and one that has gained a file is left alone.",
                "Move {0} empty folders to the Recycle Bin? They hold no files. Each is checked again first, and one that has gained a file is left alone.") +
            "\n\n" + string.Join("\n", _emptyFolders.Take(20).Select(f => "  " + f)) +
            (_emptyFolders.Count > 20 ? "\n  ..." : ""));
        if (!confirmed) return;

        var recycler = LeftoverRecycler;
        var folders = _emptyFolders;
        // Through the engine: each folder is checked again by the empty-folder rule (never a Windows
        // place or profile folder, still empty), recorded and measured.
        var outcome = await Task.Run(() => RemoveThroughEngine(folders.Select(Removals.EmptyFolderAt), recycler));
        var moved = outcome.Steps.Count(s => s.Status == DevStorage.Core.Engine.StepStatus.Done);
        var kept = outcome.Steps.Count - moved;

        AppLog.Info($"Empty folders: {moved} to the Recycle Bin, {kept} left");
        TidyStatus = Localizer.N(moved, "Moved {0} empty folder to the Recycle Bin.", "Moved {0} empty folders to the Recycle Bin.") +
            (kept > 0 ? " " + Localizer.N(kept, "{0} was left: it had gained a file or could not be moved.", "{0} were left: they had gained a file or could not be moved.") : "");
        TidyGroups.Clear();
        _emptyFolders = [];
        HasEmptyFolders = false;
    }
}
