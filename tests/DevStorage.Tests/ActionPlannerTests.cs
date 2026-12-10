using DevStorage.Core.Advice;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class ActionPlannerTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static ArtifactLocation Location(string id, bool regenerates, string? command = null) =>
        new(id, id, ArtifactCategory.PackageCache, @"%LocalAppData%\" + id,
            CleanupCommand: command, RegeneratesAutomatically: regenerates);

    private static ScanResult Result(string id, long size) => new()
    {
        LocationId = id,
        DisplayName = id,
        Category = ArtifactCategory.PackageCache,
        ResolvedPath = @"C:\fake\" + id,
        Exists = true,
        SizeBytes = size,
        FileCount = 100
    };

    private static VirtualDisk Disk(long bytes, bool sparse = false) => new()
    {
        Path = @"C:\fake\Docker\docker_data.vhdx",
        LogicalBytes = bytes,
        OnDiskBytes = bytes,
        IsSparse = sparse
    };

    [Fact]
    public void Suggests_clearing_a_cache()
    {
        var plan = ActionPlanner.Plan(
            [Result("npm", 5 * Gb)],
            [Location("npm", regenerates: true, "npm cache clean --force")],
            []);

        var action = Assert.Single(plan);
        Assert.Contains("npm", action.Title);
        Assert.Equal(5 * Gb, action.RecoverableBytes);
        Assert.Equal(Certainty.Measured, action.Certainty);
        Assert.Contains("npm cache clean --force", action.Steps);
    }

    [Fact]
    public void Temp_is_not_suggested_at_its_whole_size()
    {
        // Its command removes only files older than a week: "Clear the Temporary files, 15.1 GB" promised far more than
        // the 0.7 GB it freed. Windows junk lists the old files with their real size.
        var plan = ActionPlanner.Plan(
            [Result("windows-temp", 15 * Gb), Result("npm", 2 * Gb)],
            [Location("windows-temp", regenerates: true, "Get-ChildItem $env:TEMP ..."), Location("npm", regenerates: true, "npm cache clean --force")],
            []);

        var action = Assert.Single(plan);
        Assert.Contains("npm", action.Title);
    }

    [Fact]
    public void A_command_that_keeps_part_of_the_folder_says_up_to_and_is_not_called_measured()
    {
        // pnpm store prune keeps what projects use: the folder's size is what it frees at most.
        var plan = ActionPlanner.Plan(
            [Result("pnpm-store", 6 * Gb)],
            [Location("pnpm-store", regenerates: true, "pnpm store prune")],
            []);

        var action = Assert.Single(plan);
        Assert.Equal(Certainty.Estimated, action.Certainty);
        Assert.Contains("Up to", action.Detail);
        Assert.Equal(6 * Gb, action.RecoverableBytes);
    }

    [Fact]
    public void Never_suggests_removing_something_that_does_not_rebuild()
    {
        // Model weights and toolchains are the user's decision, not a suggestion.
        var plan = ActionPlanner.Plan(
            [Result("ollama", 30 * Gb)],
            [Location("ollama", regenerates: false)],
            []);

        Assert.Empty(plan);
    }

    [Fact]
    public void Ignores_anything_too_small_to_be_worth_attention()
    {
        var plan = ActionPlanner.Plan(
            [Result("tiny", 10 * 1024 * 1024)],
            [Location("tiny", regenerates: true)],
            []);

        Assert.Empty(plan);
    }

    [Fact]
    public void An_easy_win_outranks_a_larger_but_harder_one()
    {
        // Size alone would put the virtual disk first. It is bigger, but its
        // recoverable amount is unknown and the handling is fiddly, so the cache
        // that clears in one command should come first.
        var plan = ActionPlanner.Plan(
            [Result("npm", 10 * Gb)],
            [Location("npm", regenerates: true, "npm cache clean --force")],
            [Disk(80 * Gb)]);

        Assert.Equal(2, plan.Count);
        Assert.Contains("npm", plan[0].Title);
        Assert.Contains("Compact", plan[1].Title);
    }

    [Fact]
    public void A_virtual_disk_promises_no_figure()
    {
        var action = Assert.Single(ActionPlanner.Plan([], [], [Disk(80 * Gb)]));

        // Using the footprint as the estimate would promise the whole disk.
        Assert.Null(action.RecoverableBytes);
        Assert.Equal(Certainty.Unknown, action.Certainty);
        Assert.Contains("cannot be measured", action.Detail);
    }

    [Fact]
    public void A_sparse_disk_is_not_suggested_at_all()
    {
        // It already returns space by itself and compaction tools refuse it.
        Assert.Empty(ActionPlanner.Plan([], [], [Disk(80 * Gb, sparse: true)]));
    }

    [Fact]
    public void Duplicate_packages_appear_as_an_estimate()
    {
        var plan = ActionPlanner.Plan([], [], [],
            new NodeModulesReport
            {
                ProjectsExamined = 43,
                TotalBytes = 20 * Gb,
                Duplicates =
                [
                    new DuplicatePackage
                    {
                        Name = "typescript", Version = "5.9.3",
                        Copies = 19, BytesPerCopy = 300 * 1024 * 1024
                    }
                ]
            });

        var action = Assert.Single(plan);
        Assert.Equal(Certainty.Estimated, action.Certainty);
        Assert.Contains("pnpm", string.Join(" ", action.Steps));
    }

    [Fact]
    public void Scoring_discounts_uncertainty_and_irreversibility()
    {
        var measured = new StorageAction
        {
            Title = "a", Detail = "", RecoverableBytes = 10 * Gb,
            Certainty = Certainty.Measured,
            Reversibility = Reversibility.RebuildsAutomatically,
            Steps = []
        };

        var uncertain = measured with
        {
            Certainty = Certainty.Unknown,
            Reversibility = Reversibility.NotReversible
        };

        Assert.True(measured.Score > uncertain.Score * 5,
            "An uncertain, irreversible action should rank far below a measured, reversible one.");
    }

    [Fact]
    public void An_empty_machine_produces_an_empty_plan_rather_than_filler()
    {
        Assert.Empty(ActionPlanner.Plan([], [], []));
    }

    [Fact]
    public void A_cache_with_no_native_command_falls_back_to_a_quoted_delete()
    {
        // Gradle has no prune command of its own, but it provably rebuilds, so
        // the command builder offers a quoted absolute rmdir rather than
        // nothing. The plan carries whatever the builder decided rather than
        // making its own judgement about what is safe.
        var action = Assert.Single(ActionPlanner.Plan(
            [Result("gradle", 3 * Gb)],
            [Location("gradle", regenerates: true)],
            []));

        Assert.Equal(3 * Gb, action.RecoverableBytes);
        Assert.StartsWith(OperatingSystem.IsWindows() ? "rmdir /s /q \"" : "rm -rf '", Assert.Single(action.Steps));
    }
}
