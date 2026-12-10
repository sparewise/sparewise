using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class VirtualDiskAdvisorTests
{
    private static VirtualDisk Disk(bool sparse, long logical = 80_000_000_000, long onDisk = 80_000_000_000) =>
        new()
        {
            Path = @"C:\fake\ext4.vhdx",
            LogicalBytes = logical,
            OnDiskBytes = onDisk,
            IsSparse = sparse
        };

    [Fact]
    public void A_sparse_disk_is_told_there_is_nothing_to_run()
    {
        // Compaction tools reject sparse disks outright. Telling someone to
        // compact one sends them to an error message.
        var advice = VirtualDiskAdvisor.Advise(Disk(sparse: true));

        Assert.Empty(advice.Steps);
        Assert.Contains("sparse", advice.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nothing", advice.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Freeing_space_inside_comes_before_compacting()
    {
        // The order is the whole point. Freeing space inside returns none of it
        // to Windows; compacting returns only what is already free inside.
        // Doing one without the other is why people conclude nothing worked.
        var advice = VirtualDiskAdvisor.Advise(Disk(sparse: false));

        var shutdown = advice.Steps.ToList().FindIndex(s => s.Contains("wsl --shutdown", StringComparison.Ordinal));
        var compact = advice.Steps.ToList().FindIndex(s => s.Contains("Optimize-VHD", StringComparison.Ordinal));

        Assert.Equal(0, advice.Steps.ToList().FindIndex(s => s.Contains("step 1", StringComparison.Ordinal)));
        Assert.True(shutdown < compact, "The file must be released before it can be compacted.");
        Assert.Contains("two steps in order", advice.Explanation);
    }

    [Fact]
    public void A_docker_disk_is_told_to_prune_rather_than_fstrim()
    {
        var docker = Disk(sparse: false) with
        {
            Path = @"C:\Users\x\AppData\Local\Docker\wsl\disk\docker_data.vhdx"
        };

        Assert.Contains(VirtualDiskAdvisor.Advise(docker).Steps,
            s => s.Contains("docker system prune", StringComparison.Ordinal));
    }

    [Fact]
    public void A_wsl_distribution_is_told_to_fstrim_rather_than_prune()
    {
        // Pruning is a Docker concept; a plain distribution needs the discards
        // that fstrim issues.
        var distribution = Disk(sparse: false) with
        {
            Path = @"C:\Users\x\AppData\Local\Packages\Ubuntu\LocalState\ext4.vhdx"
        };

        var steps = VirtualDiskAdvisor.Advise(distribution).Steps;

        Assert.Contains(steps, s => s.Contains("fstrim", StringComparison.Ordinal));
        Assert.DoesNotContain(steps, s => s.Contains("docker system prune", StringComparison.Ordinal));
    }

    [Fact]
    public void The_advice_promises_no_figure()
    {
        // How much compaction returns depends on free space inside the disk,
        // which cannot be seen from outside. Inventing a number here would be
        // exactly the confident guess this tool exists to avoid.
        var advice = VirtualDiskAdvisor.Advise(Disk(sparse: false));

        Assert.Contains("cannot be measured", advice.Explanation);
        Assert.DoesNotContain("GB", advice.Explanation);
    }

    [Fact]
    public void A_sparse_disk_reports_what_it_has_already_given_back()
    {
        var disk = Disk(sparse: true, logical: 80_000_000_000, onDisk: 30_000_000_000);

        Assert.Equal(50_000_000_000, disk.ReclaimedBytes);
    }

    [Fact]
    public void A_full_disk_reports_nothing_reclaimed_rather_than_a_negative()
    {
        var disk = Disk(sparse: false, logical: 80_000_000_000, onDisk: 80_000_000_001);

        Assert.Equal(0, disk.ReclaimedBytes);
    }

    [Fact]
    public void The_diskpart_script_targets_the_file_and_detaches_afterwards()
    {
        var script = VirtualDiskAdvisor.DiskpartScript(Disk(sparse: false));

        Assert.Contains("select vdisk file=\"C:\\fake\\ext4.vhdx\"", script);
        Assert.Contains("compact vdisk", script);

        // Leaving it attached would keep the file locked.
        Assert.Contains("detach vdisk", script);
    }

    [Fact]
    public void Finds_virtual_disks_and_ignores_everything_else()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("wsl", "ext4.vhdx"), 4096);
        sandbox.CreateFile(Path.Combine("wsl", "notes.txt"), 100);
        sandbox.CreateFile(Path.Combine("hyperv", "disk.vhd"), 2048);

        var disks = VirtualDiskAdvisor.Find([sandbox.Root]);

        Assert.Equal(2, disks.Count);
        Assert.DoesNotContain(disks, d => d.Path.EndsWith(".txt", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_root_is_skipped_rather_than_fatal()
    {
        using var sandbox = new SandboxDirectory();

        Assert.Empty(VirtualDiskAdvisor.Find([Path.Combine(sandbox.Root, "nope")]));
    }

    [Fact]
    public void Finding_disks_changes_nothing()
    {
        using var sandbox = new SandboxDirectory();
        var path = sandbox.CreateFile(Path.Combine("wsl", "ext4.vhdx"), 8192);

        var before = File.GetLastWriteTimeUtc(path);
        VirtualDiskAdvisor.Find([sandbox.Root]);

        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
    }
}


/// <summary>Hyper-V checkpoints (.avhdx): found beside the disk, with Hyper-V Manager's own route and no compaction.</summary>
public sealed class HyperVCheckpointTests
{
    [Fact]
    public void A_checkpoint_is_found_and_told_to_delete_in_hyperv_manager_not_compact()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("Virtual hard disks", "Dev.vhdx"), 4096);
        sandbox.CreateFile(Path.Combine("Virtual hard disks", "Dev_8F2A1C.avhdx"), 2048);

        var disks = VirtualDiskAdvisor.Find([sandbox.Root]);
        var checkpoint = Assert.Single(disks, d => d.IsCheckpoint);
        Assert.Equal(2, disks.Count);

        var advice = VirtualDiskAdvisor.Advise(checkpoint);
        Assert.Contains("checkpoint", advice.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("merges", advice.Explanation);
        var step = Assert.Single(advice.Steps);
        Assert.Contains("Hyper-V Manager", step);
        Assert.DoesNotContain("Optimize-VHD", step);
        Assert.DoesNotContain("diskpart", step);
    }
}
