using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Making a WSL disk sparse, with a fake wsl.exe: WSL on this PC is never shut down by a test.</summary>
public sealed class WslDisksTests
{
    [Fact]
    public async Task Wsl_is_shut_down_first_then_the_disk_is_made_sparse()
    {
        var calls = new List<IReadOnlyList<string>>();
        var ok = await WslDisks.MakeSparseAsync("Ubuntu-24.04", (args, _) => { calls.Add(args); return Task.FromResult<int?>(0); });

        Assert.True(ok);
        Assert.Equal([["--shutdown"], ["--manage", "Ubuntu-24.04", "--set-sparse", "true"]], calls);
    }

    [Fact]
    public async Task A_failed_shutdown_changes_nothing_and_an_unsafe_name_is_never_passed_on()
    {
        var calls = new List<IReadOnlyList<string>>();
        Assert.False(await WslDisks.MakeSparseAsync("Ubuntu", (args, _) => { calls.Add(args); return Task.FromResult<int?>(1); }));
        Assert.Single(calls);   // stopped after the shutdown failed

        Assert.False(await WslDisks.MakeSparseAsync("x; format c:", (args, _) => { calls.Add(args); return Task.FromResult<int?>(0); }));
        Assert.Single(calls);
    }

    [Fact]
    public void Reading_this_pc_changes_nothing() => Assert.All(WslDisks.List(), d => Assert.True(d.Bytes > 0));
}
