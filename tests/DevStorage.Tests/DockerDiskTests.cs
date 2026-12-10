using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Docker's disk files, generated where Docker Desktop keeps them; nothing is ever compacted here.</summary>
public sealed class DockerDiskTests
{
    [Fact]
    public void Docker_disk_files_are_found_largest_first()
    {
        using var s = new SandboxDirectory();
        var root = Path.Combine(s.Root, "Docker", "wsl");
        s.CreateFile(Path.Combine("Docker", "wsl", "disk", "docker_data.vhdx"), 9000);
        s.CreateFile(Path.Combine("Docker", "wsl", "main", "ext4.vhdx"), 100);
        s.CreateFile(Path.Combine("Docker", "wsl", "disk", "notes.txt"), 50);

        var files = DockerDisk.Find(root);

        Assert.Equal(2, files.Count);
        Assert.EndsWith("docker_data.vhdx", files[0].Path);
        Assert.Empty(DockerDisk.Find(Path.Combine(s.Root, "missing")));
    }

    [Fact]
    public void Only_a_vhdx_inside_Dockers_folder_gets_a_compact_script()
    {
        using var s = new SandboxDirectory();
        var root = Path.Combine(s.Root, "Docker", "wsl");
        var disk = s.CreateFile(Path.Combine("Docker", "wsl", "disk", "docker_data.vhdx"), 9000);
        var elsewhere = s.CreateFile(Path.Combine("Other", "my.vhdx"), 9000);
        var deep = s.CreateFile(Path.Combine("Docker", "wsl", "a", "b", "c.vhdx"), 10);
        var notDisk = s.CreateFile(Path.Combine("Docker", "wsl", "disk", "x.txt"), 10);

        var script = DockerDisk.CompactScript(disk, root);
        Assert.NotNull(script);
        Assert.Contains($"select vdisk file=\"{disk}\"", script);
        Assert.Contains("attach vdisk readonly", script);       // read-only: the data inside is never written
        Assert.Contains("compact vdisk", script);
        Assert.Contains("detach vdisk", script);

        Assert.Null(DockerDisk.CompactScript(elsewhere, root));
        Assert.Null(DockerDisk.CompactScript(deep, root));
        Assert.Null(DockerDisk.CompactScript(notDisk, root));
        Assert.Null(DockerDisk.CompactScript(disk + "\" & del x", root));
        Assert.Null(DockerDisk.CompactScript(Path.Combine(root, "disk", "..", "..", "..", "Other", "my.vhdx"), root));
    }

    [Fact]
    public void Dockers_overcounted_figures_are_capped_and_never_promised()
    {
        const long GB = 1L << 30;
        // docker system df on a real PC: images 74.97 GB but "189.4 GB (252%)" reclaimable; 125 GB in all on a 77 GB file.
        var report = new DockerReport(true,
        [
            new DockerUsage("Images", 40, 10, (long)(74.97 * GB), (long)(189.4 * GB)),
            new DockerUsage("Containers", 21, 0, (long)(1.442 * GB), (long)(1.442 * GB)),
            new DockerUsage("Local Volumes", 8, 7, 686L << 20, 48L << 20),
            new DockerUsage("Build Cache", 234, 0, (long)(48.07 * GB), (long)(20.13 * GB))
        ], null);

        Assert.True(report.Usage[0].Overcounted);
        Assert.Equal(report.Usage[0].SizeBytes, report.Usage[0].ReclaimableShownBytes);
        var usage = DockerDisk.Measure(report, DateTime.UtcNow)!;
        Assert.False(usage.ReclaimableReliable);

        var estimate = new DockerDiskEstimate((long)(76.9 * GB), usage);
        Assert.Equal(0, estimate.EmptyBytes);            // Docker says it uses more than the file: no empty space promised
        Assert.Equal(0, estimate.ReclaimableBytes);      // and no reclaimable number shown
        Assert.True(estimate.ReclaimableUnclear);
        Assert.False(estimate.WorthCompacting(2 * GB));
    }
}
