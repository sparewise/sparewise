using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class CacheStalenessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "stale-" + Guid.NewGuid().ToString("N"));

    public CacheStalenessTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void File(string name, int bytes, DateTime lastRead)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        System.IO.File.SetLastAccessTimeUtc(path, lastRead);
    }

    [Fact]
    public void Only_files_unread_for_the_period_count_as_stale()
    {
        var now = DateTime.UtcNow;
        File(@"content\a", 3000, now.AddDays(-200));
        File(@"content\b", 1000, now.AddDays(-5));

        var age = CacheStaleness.Measure("npm-cache", "npm cache", _root, LastAccessAvailability.Enabled, now)!;

        Assert.Equal(4000, age.TotalBytes);
        Assert.Equal(3000, age.StaleBytes);
        Assert.Equal(1, age.StaleFiles);
    }

    [Fact]
    public void Without_last_read_dates_nothing_is_claimed()
    {
        File("a", 10, DateTime.UtcNow.AddDays(-500));
        Assert.Null(CacheStaleness.Measure("npm-cache", "npm cache", _root, LastAccessAvailability.Disabled, DateTime.UtcNow));
    }
}

public sealed class CacheClearUnusedPartTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clr-" + Guid.NewGuid().ToString("N"));
    private string Cache => Path.Combine(_root, "npm");
    private string Undo => Path.Combine(_root, "undo");

    public CacheClearUnusedPartTests() => Directory.CreateDirectory(Cache);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Put(string relative, DateTime lastRead)
    {
        var path = Path.Combine(Cache, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[1000]);
        File.SetLastAccessTimeUtc(path, lastRead);
        return path;
    }

    [Fact]
    public void Only_unused_files_are_set_aside_and_undo_puts_each_back_in_its_place()
    {
        var now = DateTime.UtcNow;
        var old = Put(@"content-v2\sha512\aa\old", now.AddDays(-300));
        var fresh = Put(@"content-v2\sha512\bb\fresh", now.AddDays(-2));
        var undo = new DevStorage.Core.Cleanup.UndoWindow(Undo, new NoBin());
        var age = CacheStaleness.Measure("npm-cache", "npm cache", Cache, LastAccessAvailability.Enabled, now)!;

        var (held, problem) = CacheStaleness.ClearUnusedPart(age, undo, LastAccessAvailability.Enabled, now);

        Assert.Null(problem);
        Assert.Equal(1000, held!.Bytes);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));

        Assert.True(undo.Restore(held.Id).Restored);
        Assert.True(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Caches_with_linked_insides_are_left_to_their_own_tool()
    {
        var now = DateTime.UtcNow;
        Put("x", now.AddDays(-300));
        var undo = new DevStorage.Core.Cleanup.UndoWindow(Undo, new NoBin());
        var age = new CacheAge("uv-cache", "uv cache", Cache, 1000, 1000, 1, 90);

        var (held, problem) = CacheStaleness.ClearUnusedPart(age, undo, LastAccessAvailability.Enabled, now);

        Assert.Null(held);
        Assert.Contains("own tool", problem);
        Assert.True(File.Exists(Path.Combine(Cache, "x")));
    }
}

internal sealed class NoBin : DevStorage.Core.Cleanup.IRecycler
{
    public bool TryRecycle(string path) => false;
}

public sealed class UnusedPartPlanningTests
{
    private static DevStorage.Core.Engine.Item Item(string id, string path, long bytes) => new()
    {
        Id = id, Name = id, Category = DevStorage.Core.Models.ArtifactCategory.PackageCache, Path = path, Bytes = bytes,
        Proofs = [new DevStorage.Core.Engine.RestoreProof(DevStorage.Core.Engine.RestoreProofKind.Regenerates, "rebuilds")],
        Removable = true, Reason = "t", ComesBackByDownload = true, LastUsedUtc = DateTime.UtcNow
    };

    [Fact]
    public void The_unused_part_is_taken_before_whole_caches_and_its_cache_is_not_also_taken_whole()
    {
        var undo = Path.Combine(Path.GetTempPath(), "undo");
        var pip = Path.Combine(Path.GetTempPath(), "pipcache");
        var plan = DevStorage.Core.Engine.Planner.FreeBytes(
            [Item("pip-cache", pip, 3_400), Item("npm-cache", Path.Combine(Path.GetTempPath(), "npmcache"), 5_000)],
            3_000, undo, unusedParts: [new CacheAge("pip-cache", "pip cache", pip, 3_400, 3_100, 10, 90)]);

        var first = plan.Steps.First(s => !s.OnlyIfShort);
        Assert.Equal(DevStorage.Core.Engine.Removals.UnusedPart, first.ItemId);
        Assert.Equal(3_100, first.Bytes);
        Assert.DoesNotContain(plan.Steps, s => s.ItemId == "pip-cache");
        Assert.DoesNotContain(plan.Steps, s => s.ItemId == "npm-cache" && !s.OnlyIfShort);
    }

    [Fact]
    public void A_cache_folder_inside_or_around_the_unused_part_is_not_also_taken_whole()
    {
        var undo = Path.Combine(Path.GetTempPath(), "undo");
        var pip = Path.Combine(Path.GetTempPath(), "pipcache");
        var plan = DevStorage.Core.Engine.Planner.FreeBytes(
            [Item("pip-http", Path.Combine(pip, "http"), 2_000), Item("pip-root", Path.GetTempPath() + "pipcache-other", 9_000)],
            10_000, undo, unusedParts: [new CacheAge("pip-cache", "pip cache", pip, 3_400, 3_100, 10, 90)]);

        Assert.DoesNotContain(plan.Steps, s => s.ItemId == "pip-http");
        Assert.Contains(plan.Steps, s => s.ItemId == "pip-root");
    }

    [Fact]
    public void Only_the_folder_of_a_known_package_cache_passes_the_rule()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var step = DevStorage.Core.Engine.Removals.UnusedPartOf(new CacheAge("npm-cache", "npm cache", folder, 1, 1, 1, 90));
            var verdict = DevStorage.Core.Engine.RemovalRules.Default.Check(step, DateTime.UtcNow)!;
            Assert.False(verdict.CanDelete);
        }
        finally { Directory.Delete(folder); }
    }
}
