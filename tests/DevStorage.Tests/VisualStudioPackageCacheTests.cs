using DevStorage.Core.Budgets;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>Visual Studio's installer package cache: measured from listings; the policy decides what is said.</summary>
public sealed class VisualStudioPackageCacheTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vs-packages-" + Guid.NewGuid().ToString("N"));

    public VisualStudioPackageCacheTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Microsoft.Net.4.8.SDK,version=4.8"));
        using var f = File.Create(Path.Combine(_folder, "Microsoft.Net.4.8.SDK,version=4.8", "payload.msi"));
        f.SetLength(3_000_000);
    }

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    [Fact]
    public void Kept_by_default_with_the_size_and_both_ways_to_change_it()
    {
        var s = VisualStudioPackageCache.Read(_folder, keepDownloadedPayloads: null, cachePath: null);
        Assert.Equal(VsPackageCacheSituation.Kept, s.Situation);
        Assert.Equal(3_000_000, s.Bytes);
        var advice = s.Describe(Wording.English);
        Assert.Contains("2.9 MB", advice);
        Assert.Contains("--nocache", advice);
        Assert.Contains("KeepDownloadedPayloads", advice);
    }

    [Fact]
    public void Not_kept_when_the_policy_says_so_and_not_installed_without_the_folder()
    {
        var off = VisualStudioPackageCache.Read(_folder, keepDownloadedPayloads: false, cachePath: null);
        Assert.Equal(VsPackageCacheSituation.NotKept, off.Situation);
        Assert.DoesNotContain("--nocache", off.Advice);

        var none = VisualStudioPackageCache.Read(Path.Combine(_folder, "missing"), null, null);
        Assert.Equal(VsPackageCacheSituation.NotInstalled, none.Situation);
        Assert.Null(none.Bytes);
    }
}
