using System.Text;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class WslCachesTests
{
    [Fact]
    public void Du_output_becomes_named_caches_with_their_linux_command()
    {
        var caches = WslCaches.Parse("Ubuntu", "2097152\t.npm/_cacache\n512\t.cache/pip\n1048576\t/var/cache/apt/archives\n99\tunknown\n");

        Assert.Equal(2, caches.Count); // pip is under 1 MB, the unknown line is ignored
        Assert.Equal("npm cache", caches[0].Name);
        Assert.Equal(2L * 1024 * 1024 * 1024, caches[0].Bytes);
        Assert.Equal("~/.npm/_cacache", caches[0].LinuxPath);
        Assert.Equal("sudo apt clean", caches[1].Command);
    }

    [Fact]
    public void Only_running_distributions_are_asked_and_docker_is_left_out()
    {
        Assert.Equal(["Ubuntu", "Debian"], WslCaches.ParseRunning("Ubuntu\r\n\0Debian\r\ndocker-desktop\r\n"));
        Assert.Empty(WslCaches.ParseRunning(null));
    }

    [Fact]
    public async Task Nothing_is_started_when_no_distribution_is_running()
    {
        var calls = new List<string>();
        var found = await WslCaches.FindAsync((args, _, _) =>
        {
            calls.Add(string.Join(' ', args));
            return Task.FromResult<string?>("");
        });

        Assert.Empty(found);
        Assert.Single(calls); // only the list of running distributions
    }

    [Fact]
    public async Task A_running_distribution_is_asked_once_with_sizes_only()
    {
        var found = await WslCaches.FindAsync((args, _, _) => Task.FromResult<string?>(
            args[0] == "-l" ? "Ubuntu\r\n" : "3145728\t.cache/huggingface\n"));

        var hf = Assert.Single(found);
        Assert.Equal("Ubuntu", hf.Distro);
        Assert.Equal("hf cache prune", hf.Command);
    }

    [Fact]
    public void The_script_only_measures()
    {
        var script = WslCaches.Script();
        Assert.Contains("du -sxk", script);
        Assert.DoesNotContain("rm ", script);
        Assert.DoesNotContain("clean", script);
    }
}
