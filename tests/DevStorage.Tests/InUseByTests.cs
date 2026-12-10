using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>Windows' Restart Manager naming the program that holds a file: this test's own process, on a generated file.</summary>
public sealed class InUseByTests
{
    [Fact]
    public void The_program_holding_a_file_open_is_named_and_a_free_file_names_nobody()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var s = new SandboxDirectory();
        var held = s.CreateFile(Path.Combine("cache", "held.bin"), 100);
        var free = s.CreateFile(Path.Combine("cache", "free.bin"), 100);

        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var programs = InUseBy.Programs([held]);
            var me = System.Diagnostics.Process.GetCurrentProcess();
            // Windows names it by its window title or file description; either way it is this test host.
            Assert.NotEmpty(programs);
            Assert.Contains(programs, p => p.Contains(me.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                                         p.Contains("testhost", StringComparison.OrdinalIgnoreCase) ||
                                         p.Contains(".NET", StringComparison.OrdinalIgnoreCase));
        }

        Assert.Empty(InUseBy.Programs([free]));
        Assert.Empty(InUseBy.Programs([]));
        Assert.Equal(2, InUseBy.FilesLeftIn(Path.Combine(s.Root, "cache")).Count());
    }
}
