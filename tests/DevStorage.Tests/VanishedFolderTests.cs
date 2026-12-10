using System.Collections.Concurrent;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// A folder can disappear between being listed and being walked: a temp folder,
/// another tool's build output. That once threw from the enumerator's
/// constructor, outside the walk's error handling, and crashed the whole scan.
/// Found by a test that failed only when other tests deleted temp folders at
/// the same moment.
/// </summary>
public sealed class VanishedFolderTests
{
    [Fact]
    public void Walking_a_folder_that_no_longer_exists_is_counted_not_thrown()
    {
        using var sandbox = new SandboxDirectory();
        var gone = Path.Combine(sandbox.Root, "vanished");

        var tally = DirectorySizer.Walk(gone, recurse: true,
            new ConcurrentDictionary<(uint, ulong), byte>(), probeEveryFile: false, cluster: 0, CancellationToken.None);

        Assert.Equal(1, tally.Denied);
        Assert.Equal(0, tally.TotalBytes);
    }
}
