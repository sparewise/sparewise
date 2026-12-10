using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;
using Xunit;

namespace DevStorage.Tests;

public sealed class StorageOverviewTests
{
    private const long GB = 1L << 30;

    [Fact]
    public void The_drive_is_split_into_parts_that_add_up_and_safety_comes_from_the_deletion_rules()
    {
        using var s = new SandboxDirectory();
        var npm = Path.Combine(s.Root, "npm-cache");
        var models = Path.Combine(s.Root, "models");
        Directory.CreateDirectory(npm); Directory.CreateDirectory(models);
        ArtifactLocation[] locations =
        [
            new("npm-cache", "npm cache", ArtifactCategory.PackageCache, npm, RegeneratesAutomatically: true),
            new("ollama-models", "Ollama models", ArtifactCategory.AiModels, models, RegeneratesAutomatically: false)
        ];
        ScanResult[] results =
        [
            new() { LocationId = "npm-cache", DisplayName = "npm cache", Category = ArtifactCategory.PackageCache, ResolvedPath = npm, Exists = true, SizeBytes = 3 * GB },
            new() { LocationId = "ollama-models", DisplayName = "Ollama models", Category = ArtifactCategory.AiModels, ResolvedPath = models, Exists = true, SizeBytes = 20 * GB }
        ];
        var drive = new DriveCapacity { Name = @"C:\", TotalBytes = 100 * GB, FreeBytes = 10 * GB };

        var o = StorageOverview.Build(drive, results, locations);

        Assert.Equal(100 * GB, o.Slices.Sum(x => x.Bytes));
        Assert.Equal(3 * GB, o.SafeToClearBytes);
        Assert.Equal(20 * GB, o.Bytes(OverviewPart.AiModels));
        Assert.Equal(67 * GB, o.Bytes(OverviewPart.WindowsAppsAndFiles));
        Assert.Equal(90, o.PercentFull);
        Assert.Equal("Ollama models", o.Biggest[0].Name);
        Assert.Contains("90% full", o.Describe());
        Assert.Contains("3.0 GB can be freed", o.Describe());
    }

    [Fact]
    public void Without_a_scan_it_says_so_instead_of_guessing()
    {
        var o = StorageOverview.Build(new DriveCapacity { Name = @"C:\", TotalBytes = 100 * GB, FreeBytes = 40 * GB }, [], []);
        Assert.False(o.HasScan);
        Assert.Contains("Scan to see", o.Describe());
    }
}
