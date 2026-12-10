using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class MinimumRowTests
{
    private sealed class FixedScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>(results);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static ScanResult Result(string id, long bytes) => new()
    {
        LocationId = id, DisplayName = id, Category = ArtifactCategory.PackageCache, ResolvedPath = @"C:\x\" + id, Exists = true, SizeBytes = bytes
    };

    [Fact]
    public async Task Places_of_a_few_kilobytes_are_measured_but_not_listed()
    {
        var vm = new MainViewModel(new FixedScanner(Result("npm-cache", 5L << 20), Result("pip-cache", 40 << 10)), null, new FakeClipboard())
        {
            MinimumRowBytes = 1L << 20
        };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal(["npm-cache"], vm.Rows.Select(r => r.LocationId));
    }
}
