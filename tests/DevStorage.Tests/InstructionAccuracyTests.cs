using DevStorage.Core.Advice;
using DevStorage.Core.Analysis;
using DevStorage.Core.Locations;

namespace DevStorage.Tests;

/// <summary>
/// Every instruction shown to a user has to be real, correct and complete.
///
/// Each of these was wrong in a shipped build, found by checking the commands
/// against the tools' own help rather than by reading the code: a plan step
/// that only converted a lockfile, one that installed pip, a diskpart script
/// file nobody was ever given, a poetry cache name that does not exist, a
/// bazel command that only works inside a workspace, and a docker prune that
/// silently deleted volume data.
/// </summary>
public sealed class InstructionAccuracyTests
{
    private static IEnumerable<string> EveryShownInstruction()
    {
        foreach (var location in EveryTable.Rows)
        {
            if (location.CleanupCommand is { } command) yield return command;
            if (UninstallRoutes.For(location.Id) is { } route) yield return route;
        }

        var disk = new VirtualDisk
        {
            Path = @"C:\Users\x\AppData\Local\Docker\wsl\disk\docker_data.vhdx",
            LogicalBytes = 1, OnDiskBytes = 1, IsSparse = false
        };

        foreach (var step in VirtualDiskAdvisor.Advise(disk).Steps) yield return step;
    }

    [Fact]
    public void Nothing_refers_to_a_file_the_user_was_never_given()
    {
        foreach (var instruction in EveryShownInstruction())
        {
            Assert.DoesNotContain(".txt", instruction.Replace("requirements.txt", ""),
                StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void No_docker_instruction_deletes_volumes_by_default()
    {
        // Volumes can hold a database. Removing them has to be the user's
        // deliberate addition, never the default.
        foreach (var instruction in EveryShownInstruction().Where(i => i.Contains("docker system prune")))
        {
            Assert.False(
                instruction.StartsWith("docker system prune -a --volumes", StringComparison.Ordinal),
                $"Deletes volumes by default: {instruction}");
        }
    }

    [Fact]
    public void Compaction_says_it_needs_an_administrator()
    {
        var disk = new VirtualDisk
        {
            Path = @"C:\x\ext4.vhdx", LogicalBytes = 1, OnDiskBytes = 1, IsSparse = false
        };

        var steps = VirtualDiskAdvisor.Advise(disk).Steps;

        Assert.Contains(steps, s => s.Contains("Optimize-VHD") && s.Contains("administrator"));
        Assert.Contains(steps, s => s.Contains("diskpart") && s.Contains("administrator"));
    }

    [Fact]
    public void The_diskpart_route_is_complete_in_itself()
    {
        var disk = new VirtualDisk
        {
            Path = @"C:\x\ext4.vhdx", LogicalBytes = 1, OnDiskBytes = 1, IsSparse = false
        };

        var diskpart = VirtualDiskAdvisor.Advise(disk).Steps.Single(s => s.Contains("diskpart"));

        foreach (var command in new[] { "select vdisk file=", "attach vdisk", "compact vdisk", "detach vdisk" })
            Assert.Contains(command, diskpart);
    }

    [Fact]
    public void Poetry_names_a_cache_that_exists()
    {
        Assert.Equal("poetry cache clear --all PyPI", KnownLocations.Windows.Single(l => l.Id == "poetry-cache").CleanupCommand);
    }

    [Fact]
    public void Bazel_offers_no_command_that_only_works_inside_a_workspace()
    {
        Assert.Null(KnownLocations.Windows.Single(l => l.Id == "bazel-output").CleanupCommand);
    }

    [Fact]
    public void The_pnpm_step_actually_shares_packages()
    {
        // pnpm import only converts a lockfile; pnpm install is what links from
        // the shared store.
        var plan = ActionPlanner.Plan([], [], [],
            new NodeModulesReport
            {
                ProjectsExamined = 2,
                TotalBytes = 1,
                Duplicates =
                [
                    new DuplicatePackage
                    {
                        Name = "x", Version = "1", Copies = 2, BytesPerCopy = 1024L * 1024 * 1024
                    }
                ]
            });

        var steps = string.Join(" ", plan.Single().Steps);

        Assert.Contains("pnpm install", steps);
        Assert.DoesNotContain("pnpm import", steps);
    }

    [Fact]
    public void The_python_step_does_not_pretend_seed_packages_share_anything()
    {
        var plan = ActionPlanner.Plan([], [], [], null,
            new PythonEnvironmentReport
            {
                EnvironmentsExamined = 2,
                Duplicates =
                [
                    new DuplicateDistribution
                    {
                        Name = "x", Version = "1", Copies = 2, BytesPerCopy = 1024L * 1024 * 1024
                    }
                ]
            });

        Assert.DoesNotContain("--seed", string.Join(" ", plan.Single().Steps));
    }
}
