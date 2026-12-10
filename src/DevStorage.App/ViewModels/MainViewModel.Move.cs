using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Move to another drive" for a folder of the person's own files open on the
/// drive map (VerifiedMove): pick an SD card or USB drive, every file is copied
/// and read back to check it, and only when every one matches may the originals
/// go to the Recycle Bin, after a second question. Offered only inside the
/// person's own folders: moving Windows, programs or app data breaks them.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where removed originals go; faked in tests.</summary>
    public IRecycler MoveRecycler { get; init; } = new Recycler();

    /// <summary>Free space at a destination; faked in tests.</summary>
    public Func<string, long?> FreeSpaceAt { get; init; } = path => new DriveCapacityReader().ForPath(path)?.FreeBytes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MoveFolderToDriveCommand))]
    private bool _isMovingFolder;

    /// <summary>The open folder is inside one of the person's own folders (not the folder itself).</summary>
    public bool CanMoveOpenFolder =>
        _openFolder is { } f && !IsMovingFolder && !IsMappingDrive &&
        PersonalFoldersAndDownloads().Any(p => IsStrictlyInside(f.FullPath, p));

    private IEnumerable<string> PersonalFoldersAndDownloads() =>
        PersonalFolders().Select(p => p.Path).Append(DownloadsFolder ?? DevStorage.Core.Analysis.DownloadsProvenance.DefaultFolder);

    private static bool IsStrictlyInside(string path, string folder)
    {
        var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand(CanExecute = nameof(CanMoveOpenFolder))]
    private async Task MoveFolderToDriveAsync()
    {
        if (_openFolder is not { } folder) return;
        var source = folder.FullPath;
        var name = Path.GetFileName(source);

        var destination = _folderPicker.PickFolder(Localizer.F("Choose where to move {0}, such as an SD card or USB drive", name));
        if (destination is null) return;

        var problem = VerifiedMove.Check(source, destination, folder.Bytes, FreeSpaceAt);
        if (problem != MoveProblem.None)
        {
            DriveMapStatus = problem switch
            {
                MoveProblem.SameDrive => Localizer.T("Choose a different drive, such as an SD card or USB drive: moving within the same drive frees nothing."),
                MoveProblem.NotEnoughSpace => Localizer.F("There is not enough free space there for {0}.", LocationRowViewModel.FormatSize(folder.Bytes)),
                MoveProblem.AlreadyThere => Localizer.F("A folder named {0} is already there. Choose another place.", name),
                MoveProblem.InsideItself => Localizer.T("Choose a place outside the folder being moved."),
                MoveProblem.HasLinks => Localizer.T("This folder holds links or cloud-only files, so a copy could not be checked completely. It was not moved."),
                _ => Localizer.F("Could not open {0}.", source)
            };
            return;
        }

        if (!_confirmation.Confirm(Localizer.T("Move to another drive"),
                Localizer.F("Copy {0} ({1}, {2:N0} files) to {3}?", name, LocationRowViewModel.FormatSize(folder.Bytes), folder.FileCount, destination) + "\n\n" +
                Localizer.T("Every file is read back and checked after copying. Your originals stay where they are until every file matches; then you choose whether to remove them.")))
            return;

        IsMovingFolder = true;
        try
        {
            var progress = new Progress<(int Files, long Bytes)>(p =>
                DriveMapStatus = Localizer.F("Copying and checking: {0:N0} files, {1}...", p.Files, LocationRowViewModel.FormatSize(p.Bytes)));
            var result = await Task.Run(() => VerifiedMove.CopyAndVerify(source, destination, progress));
            var target = VerifiedMove.TargetFor(source, destination);

            if (!result.AllVerified)
            {
                AppLog.Warn($"Move of {source}: {result.Mismatched.Count} mismatched, {result.Failed.Count} failed; originals kept");
                DriveMapStatus = Localizer.F("{0} files did not match and {1} could not be copied, so nothing was removed: your originals are where they were. The partial copy is at {2}.",
                    result.Mismatched.Count, result.Failed.Count, target);
                return;
            }

            var remove = _confirmation.Confirm(Localizer.T("Remove the originals?"),
                Localizer.F("All {0:N0} files were copied to {1} and checked.", result.Files, target) + "\n\n" +
                Localizer.T("Move the originals to the Recycle Bin? The space comes back when it is emptied. Your files stay on the other drive; while that drive is not plugged in, they are not on this PC."));

            // Only after a fully verified copy, and through the engine, which checks the copy is complete again.
            if (remove && result.AllVerified &&
                RemoveThroughEngine([DevStorage.Core.Engine.Removals.MovedOriginalAt(source, target, result.Bytes)], MoveRecycler)
                    .Steps.Any(s => s.Status == DevStorage.Core.Engine.StepStatus.Done))
            {
                AppLog.Info($"Moved {source} to {target}: {result.Files} files verified, originals recycled");
                DriveMapStatus = Localizer.F("Moved {0} to {1}. The originals are in the Recycle Bin; the space comes back when it is emptied.", name, target);
            }
            else
            {
                DriveMapStatus = remove
                    ? Localizer.F("Copied and checked {0:N0} files to {1}, but the originals could not go to the Recycle Bin. Nothing was removed.", result.Files, target)
                    : Localizer.F("Copied and checked {0:N0} files to {1}. The originals were kept.", result.Files, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Move failed", ex);
            DriveMapStatus = Localizer.F("The folder could not be copied: {0}. Nothing was removed.", ex.Message);
        }
        finally
        {
            IsMovingFolder = false;
        }
    }
}
