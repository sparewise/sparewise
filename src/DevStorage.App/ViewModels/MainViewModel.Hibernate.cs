using System.IO;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Hibernate an idle project from the projects list: packed into one archive without what rebuilds, checked file
/// by file, and only then moved to the Recycle Bin, after one confirmation. The archive is an ordinary .zip, so the
/// project comes back by opening it in File Explorer (or sparewise restore-project).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where archives go; replaceable for tests.</summary>
    public string HibernationFolder { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Sparewise hibernated projects");

    /// <summary>Where hibernated projects go; replaceable for tests.</summary>
    public DevStorage.Core.Cleanup.IRecycler HibernationRecycler { get; init; } = new DevStorage.Core.Cleanup.Recycler();

    /// <summary>Unpacks a hibernated project where it was, after one confirmation; never over a folder that is there.</summary>
    [RelayCommand]
    private async Task RestoreProjectAsync(ReportRowViewModel? row)
    {
        if (row?.RestoreArchive is not { } archive) return;
        if (!_confirmation.Confirm(Localizer.T("Restore project"),
                Localizer.F("Put {0} back where it was?", row.Title) + "\n\n" +
                Localizer.T("The archive stays until you remove it. Folders that rebuild by themselves come back with the project's own install command.")))
            return;
        var (folder, rebuild, error) = await Task.Run(() => ProjectHibernation.Restore(archive));
        AppLog.Info($"Restore {archive}: {error ?? folder}");
        if (error is not null) { StatusText = Localizer.F("{0} was left as it is: {1}", row.Title, error); return; }
        StatusText = Localizer.F("{0} is back in {1}.", row.Title, folder!) +
                     (rebuild.Count > 0 ? " " + Localizer.F("To bring back what was left out, run there: {0}", string.Join("; ", rebuild)) : "");
        foreach (var section in ReportSections.ToList())
        {
            var i = ReportSections.IndexOf(section);
            ReportSections[i] = section with { Rows = section.Rows.Select(r => r == row ? r with { RestoreArchive = null } : r).ToList() };
        }
    }

    /// <summary>Ends a left-over developer process after one confirmation; checked again first. Replaceable for tests.</summary>
    public Func<LeftRunning, string?> EndLeftOverProcess { get; init; } = chosen => AgentSessions.EndLeftOver(chosen);

    [RelayCommand]
    private async Task EndProcessAsync(ReportRowViewModel? row)
    {
        if (row?.EndProcess is not { } process) return;
        if (!_confirmation.Confirm(Localizer.T("End process"),
                Localizer.F("End {0} (process {1})? It is still running after what started it closed.", process.Name, process.Id) + "\n\n" +
                Localizer.T("Anything unsaved in it is lost. A dev server or script can be started again from its project.")))
            return;
        var problem = await Task.Run(() => EndLeftOverProcess(process));
        AppLog.Info($"End process {process.Name} {process.Id}: {problem ?? "ended"}");
        StatusText = problem is null ? Localizer.F("Ended {0}.", process.Name) : Localizer.F("{0} was left running: {1}", process.Name, problem);
        if (problem is null)
            foreach (var section in ReportSections.ToList())
            {
                var i = ReportSections.IndexOf(section);
                ReportSections[i] = section with { Rows = section.Rows.Where(r => r != row).ToList() };
            }
    }

    [RelayCommand]
    private Task HibernateProjectAsync(ProjectRowViewModel? row) =>
        row is null ? Task.CompletedTask : HibernateAsync(row.ProjectPath, row.ProjectName);

    /// <summary>From the idle projects card: a whole repository, or a project with its parts.</summary>
    [RelayCommand]
    private async Task HibernateIdleAsync(ReportRowViewModel? row)
    {
        if (row?.HibernatePath is not { } path) return;
        await HibernateAsync(path, Path.GetFileName(path));
        if (!Directory.Exists(path))
            foreach (var section in ReportSections.ToList())
            {
                var i = ReportSections.IndexOf(section);
                ReportSections[i] = section with { Rows = section.Rows.Where(r => r != row).ToList() };
            }
    }

    private async Task HibernateAsync(string project, string name)
    {
        if (!_confirmation.Confirm(Localizer.T("Hibernate project"),
                Localizer.F("Pack {0} into one archive in {1}, then move the project to the Recycle Bin?", name, HibernationFolder) + "\n\n" +
                Localizer.T("Its source, lockfiles and git history are kept. Folders that rebuild by themselves (such as node_modules) are left out.") + " " +
                Localizer.T("Every file is checked in the archive first; if anything differs, the project stays where it is.") + "\n\n" +
                Localizer.T("To bring it back, open the archive in File Explorer and copy the folder out.")))
            return;

        StatusText = Localizer.F("Packing {0}...", name);
        var packed = await Task.Run(() => ProjectHibernation.Hibernate(project, HibernationFolder));
        if (packed.Error is { } error)
        {
            StatusText = Localizer.F("{0} was left as it is: {1}", name, error);
            return;
        }

        var outcome = await Task.Run(() => RemoveThroughEngine([DevStorage.Core.Engine.Removals.HibernatedOriginalAt(project, packed.Archive, packed.ProjectBytes)], HibernationRecycler));
        var moved = outcome.Steps.Any(s => s.Status == DevStorage.Core.Engine.StepStatus.Done);
        AppLog.Info($"Hibernate {project}: archive {packed.Archive}, {(moved ? "to the Recycle Bin" : "left")}");
        if (moved)
            foreach (var r in Projects.Where(p => p.ProjectPath.Equals(project, StringComparison.OrdinalIgnoreCase) || p.ProjectPath.StartsWith(project + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList()) Projects.Remove(r);
        RefreshIdleProjectsClear();
        StatusText = moved
            ? Localizer.F("{0} is packed into {1} ({2}) and the project is in the Recycle Bin.", name, packed.Archive, LocationRowViewModel.FormatSize(packed.ArchiveBytes))
            : Localizer.F("{0} is packed into {1}, but the project stayed where it is: {2}", name, packed.Archive, outcome.Steps.FirstOrDefault()?.Detail ?? "");
    }
}
