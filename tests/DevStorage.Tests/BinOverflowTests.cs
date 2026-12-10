using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class BinOverflowTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public void Warns_per_drive_when_the_bin_would_overflow_and_says_nothing_otherwise()
    {
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            BinOverflow = (path, add) => path.StartsWith("C", StringComparison.OrdinalIgnoreCase) && add > (5L << 30) ? (20L << 30, 18L << 30) : null
        };

        var note = vm.BinOverflowNote([(@"C:\a", 4L << 30), (@"C:\b", 3L << 30), (@"D:\c", 9L << 30)]);
        Assert.Contains("C:", note);
        Assert.DoesNotContain("D:", note);

        Assert.Equal("", vm.BinOverflowNote([(@"C:\a", 1L << 30)]));
    }
}
