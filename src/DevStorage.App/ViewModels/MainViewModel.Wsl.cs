using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One WSL distribution on the Free space now page.</summary>
public sealed record WslRowViewModel(string Name, string Detail, string Size, bool CanMakeSparse)
{
    /// <summary>Docker Desktop's disk file, which is compacted with diskpart instead (it is not a WSL distribution).</summary>
    public string? DockerDiskPath { get; init; }
    public bool CanCompactDocker => DockerDiskPath is not null;

    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;
}

/// <summary>
/// WSL disks that never give space back: one confirmation makes a distribution's disk sparse,
/// after which it returns space to Windows by itself. WSL is shut down for it, which closes any
/// open Linux windows; the confirmation says so.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<WslRowViewModel> WslRows { get; } = [];
    [ObservableProperty] private string _wslStatus = "";
    [ObservableProperty] private bool _hasWsl;

    /// <summary>The distributions; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyList<WslDistro>> ListWsl { get; init; } = WslDisks.List;

    /// <summary>Docker Desktop's disk files; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyList<DockerDiskFile>> ListDockerDisks { get; init; } = () => DockerDisk.Find();

    /// <summary>Docker Desktop's processes still running; compacting is refused while any is. Replaceable for tests.</summary>
    public Func<IReadOnlyList<string>> RunningDocker { get; init; } = DockerDisk.RunningDockerProcesses;

    /// <summary>Docker's disk folder, for the path check before compacting; this PC's by default.</summary>
    public string? DockerWslRoot { get; init; }

    /// <summary>Docker's own figures (docker system df); read only while Docker runs. Replaceable for tests.</summary>
    public Func<DockerReport> ReadDockerReport { get; init; } = DockerReclaimable.Analyse;

    /// <summary>Where the last figures Docker gave are kept, for when it is stopped. Replaceable for tests.</summary>
    public string DockerUsageFile { get; init; } = Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "docker-usage.json");

    /// <summary>Docker's disk is worth compacting only when it is big enough for the space to matter.</summary>
    public const long DockerDiskWorthBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Runs wsl.exe. Replaceable for tests, so a test never shuts WSL down.</summary>
    public WslDisks.Runner WslRunner { get; init; } = WslDisks.DefaultRunner;

    private void FindWslDisks()
    {
        var distros = ListWsl();
        WslRows.Clear();
        foreach (var d in distros)
            WslRows.Add(new WslRowViewModel(d.Name,
                d.Sparse ? Localizer.T("Gives space back to Windows by itself.") : Localizer.T("Grows but never gives space back to Windows."),
                LocationRowViewModel.FormatSize(d.Bytes), !d.Sparse));
        var dockerDisks = ListDockerDisks().Where(d => d.Bytes >= DockerDiskWorthBytes).ToList();
        if (dockerDisks.Count > 0)
        {
            var usage = DockerUsageNow();
            foreach (var d in dockerDisks)
            {
                // Only the main data disk holds what Docker reports; its small helper disks are left to Docker.
                var estimate = new DockerDiskEstimate(d.Bytes, d == dockerDisks[0] ? usage : null);
                var worth = estimate.WorthCompacting(DockerDiskWorthBytes);
                var detail = !estimate.Known
                    ? Localizer.T("Start Docker Desktop once so Sparewise can see how much of it is empty.")
                    : worth
                        ? Localizer.F("{0} of it is empty space Docker no longer uses; compacting gives it back.", LocationRowViewModel.FormatSize(estimate.EmptyBytes))
                        : Localizer.T("Docker uses nearly all of it, so compacting would give back little.");
                if (estimate.ReclaimableBytes >= DockerDiskWorthBytes)
                    detail += " " + Localizer.F("docker system prune can free {0} more first.", LocationRowViewModel.FormatSize(estimate.ReclaimableBytes));
                else if (estimate.ReclaimableUnclear)
                    detail += " " + Localizer.T("docker system prune may free space inside it first; Docker's own figures for this are unreliable.");
                WslRows.Add(new WslRowViewModel(Localizer.T("Docker Desktop data"), detail, LocationRowViewModel.FormatSize(d.Bytes), false)
                {
                    DockerDiskPath = worth ? d.Path : null
                });
            }
        }
        HasWsl = WslRows.Count > 0;
    }

    /// <summary>Docker's figures now when it runs (and saved for later), otherwise the last ones saved.</summary>
    private DockerUsageSnapshot? DockerUsageNow()
    {
        var now = DateTime.UtcNow;
        if (RunningDocker() is { Count: > 0 } && DockerDisk.Measure(ReadDockerReport(), now) is { } fresh)
        {
            DockerDisk.SaveUsage(DockerUsageFile, fresh);
            return fresh;
        }
        return DockerDisk.LoadUsage(DockerUsageFile, now);
    }

    /// <summary>
    /// Gives Docker's disk its empty space back: Docker must be closed (refused otherwise), WSL is shut down,
    /// then diskpart compacts the file behind one administrator prompt. Only the empty space inside the
    /// file is given back; images, containers and volumes stay as they are. The file is measured before and after.
    /// </summary>
    [RelayCommand]
    private async Task CompactDockerDiskAsync(WslRowViewModel? row)
    {
        if (row?.DockerDiskPath is not { } path) return;
        var script = DockerDisk.CompactScript(path, DockerWslRoot);
        if (script is null) { WslStatus = Localizer.T("That file is not Docker's disk, so it was left alone."); return; }

        if (RunningDocker() is { Count: > 0 })
        {
            WslStatus = Localizer.T("Quit Docker Desktop first (right-click its icon by the clock, then Quit Docker Desktop), then try again.");
            return;
        }
        if (!_confirmation.Confirm(Localizer.T("Give Docker's empty space back"),
                Localizer.F("Give the empty space inside Docker's disk ({0}) back to Windows?", row.Size) + "\n\n" +
                Localizer.T("Your images, containers and volumes stay exactly as they are; only empty space is given back. WSL is shut down first, which closes any open Linux windows. Windows then asks for administrator permission to compact the disk; this can take a few minutes.")))
            return;

        var before = new FileInfo(path).Length;
        WslStatus = Localizer.T("Compacting Docker's disk. This can take a few minutes...");
        if (await WslRunner(["--shutdown"], CancellationToken.None) != 0)
        {
            WslStatus = Localizer.T("WSL could not be shut down, so Docker's disk was left alone.");
            return;
        }

        var scriptFile = Path.Combine(Path.GetTempPath(), $"sparewise-compact-{Guid.NewGuid():N}.txt");
        bool? ran;
        try
        {
            await File.WriteAllTextAsync(scriptFile, script);
            ran = await RunElevated("diskpart.exe", $"/s \"{scriptFile}\"");
        }
        finally
        {
            try { File.Delete(scriptFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        var after = new FileInfo(path).Length;
        AppLog.Info($"Docker disk compact: {(ran is null ? "declined" : ran.Value ? "ran" : "failed")}, {before} -> {after}");
        FindWslDisks();
        WslStatus = ran switch
        {
            null => Localizer.T("Nothing was changed: administrator permission was not given."),
            false => Localizer.T("Docker's disk could not be compacted. Make sure Docker Desktop is closed, then try again."),
            _ when after < before => Localizer.F("Docker's disk gave back {0}. Your images and containers are unchanged.", LocationRowViewModel.FormatSize(before - after)),
            _ => Localizer.T("Docker's disk had no empty space to give back. Run docker system prune first to free space inside it.")
        };
    }

    [RelayCommand]
    private async Task MakeWslSparseAsync(WslRowViewModel? row)
    {
        if (row is null || !row.CanMakeSparse) return;
        if (!_confirmation.Confirm(Localizer.T("Let the WSL disk give space back"),
                Localizer.F("Let the disk of {0} ({1}) give space back to Windows by itself from now on?", row.Name, row.Size) + "\n\n" +
                Localizer.T("WSL is shut down first, which closes any open Linux windows and stops running Linux programs. Nothing inside the disk is changed or deleted.")))
            return;

        var ok = await WslDisks.MakeSparseAsync(row.Name, WslRunner);
        AppLog.Info($"WSL sparse {row.Name}: {(ok ? "done" : "failed")}");
        FindWslDisks();
        WslStatus = ok
            ? Localizer.F("{0} now gives space back to Windows by itself as files are deleted inside it.", row.Name)
            : Localizer.F("{0} could not be changed. WSL may need updating: run wsl --update, then try again.", row.Name);
    }
}
