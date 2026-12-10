using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Clearing project build and dependency folders (node_modules, venv, target, bin/obj...) from the projects list:
/// one folder, or those of every project unchanged for six months. They go to the Recycle Bin after one
/// confirmation, through the engine, which checks each folder again: still that tool's output beside its project
/// file, not committed to git, not in a protected place. The project rebuilds them with its own install or build.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where cleared project folders go; replaceable for tests.</summary>
    public DevStorage.Core.Cleanup.IRecycler ProjectRecycler { get; init; } = new DevStorage.Core.Cleanup.Recycler();

    [ObservableProperty] private string _idleProjectsClearLabel = "";
    [ObservableProperty] private bool _hasIdleProjectsToClear;

    /// <summary>Called whenever the projects list changes.</summary>
    private void RefreshIdleProjectsClear()
    {
        var idle = Projects.Where(p => p.IsIdleProject).ToList();
        HasIdleProjectsToClear = idle.Count > 0;
        IdleProjectsClearLabel = HasIdleProjectsToClear
            ? Localizer.F("Clear build folders of idle projects ({0})", LocationRowViewModel.FormatSize(idle.Sum(p => p.Artifact.SizeBytes)))
            : "";
    }

    [RelayCommand]
    private Task ClearProjectFolderAsync(ProjectRowViewModel? row) =>
        row is null ? Task.CompletedTask : ClearProjectFoldersAsync([row]);

    [RelayCommand]
    private Task ClearIdleProjectFoldersAsync() => ClearProjectFoldersAsync(Projects.Where(p => p.IsIdleProject).ToList());

    private async Task ClearProjectFoldersAsync(List<ProjectRowViewModel> rows)
    {
        if (rows.Count == 0) return;
        var total = LocationRowViewModel.FormatSize(rows.Sum(r => r.Artifact.SizeBytes));
        var message = rows.Count == 1
            ? Localizer.F("Move {0} of {1} ({2}) to the Recycle Bin?", rows[0].Kind, rows[0].ProjectName, total)
            : Localizer.F("Move the build and dependency folders of {0} projects ({1}) to the Recycle Bin?", rows.Select(r => r.ProjectPath).Distinct().Count(), total);
        if (!_confirmation.Confirm(Localizer.T("Clear project folders"),
                message + "\n\n" +
                ConfirmList(rows.Select(r => $"  {r.Size}  {r.ProjectName}\\{r.Kind}")) + "\n\n" +
                Localizer.T("Each project rebuilds them with its own install or build (npm install, pip install, dotnet build...). Folders committed to git are never touched.") + " " +
                Localizer.T("It goes to the Recycle Bin, so you can put it back. The space comes back when the bin is emptied.") +
                BinOverflowNote(rows.Select(r => (r.ArtifactPath, r.Artifact.SizeBytes)))))
            return;

        var moved = await MoveProjectFoldersAsync(rows);
        StatusText = Localizer.F("Moved {0} to the Recycle Bin.", LocationRowViewModel.FormatSize(moved)) +
                     (_lastProjectLeft is { } left ? " " + Localizer.F("{0} was left where it is: {1}", left.Step.Name, left.Detail ?? "") : "");
    }

    private DevStorage.Core.Engine.StepOutcome? _lastProjectLeft;

    /// <summary>Moves the folders through the engine (each checked again) and takes the moved ones off the list. Returns the bytes moved.</summary>
    private async Task<long> MoveProjectFoldersAsync(List<ProjectRowViewModel> rows)
    {
        var steps = rows.Select(r => DevStorage.Core.Engine.Removals.ProjectBuildAt(r.ArtifactPath, r.Artifact.SizeBytes, $"{r.ProjectName}\\{r.Kind}")).ToList();
        var outcome = await Task.Run(() => RemoveThroughEngine(steps, ProjectRecycler));
        var done = outcome.Steps.Where(s => s.Status == DevStorage.Core.Engine.StepStatus.Done).Select(s => s.Step.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AppLog.Info($"Project folders: {done.Count} of {steps.Count} to the Recycle Bin");
        var moved = rows.Where(r => done.Contains(r.ArtifactPath)).Sum(r => r.Artifact.SizeBytes);
        foreach (var r in rows.Where(r => done.Contains(r.ArtifactPath)).ToList()) Projects.Remove(r);
        RefreshIdleProjectsClear();
        _lastProjectLeft = outcome.Steps.FirstOrDefault(s => s.Status != DevStorage.Core.Engine.StepStatus.Done);
        return moved;
    }
}
