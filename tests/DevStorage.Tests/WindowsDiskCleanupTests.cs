using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>The Disk Cleanup command is built here and checked; it is never run by a test.</summary>
public sealed class WindowsDiskCleanupTests
{
    [Fact]
    public void Nothing_that_holds_the_persons_files_or_a_way_back_is_ever_marked()
    {
        var command = WindowsDiskCleanup.Command();

        Assert.Empty(WindowsDiskCleanup.Categories.Intersect(WindowsDiskCleanup.NeverIncluded));
        foreach (var never in WindowsDiskCleanup.NeverIncluded)
            Assert.DoesNotContain("\\" + never + "\"", command);
    }

    [Fact]
    public void Each_category_is_marked_then_cleaned_then_unmarked_in_that_order()
    {
        var command = WindowsDiskCleanup.Command();

        Assert.StartsWith("/c reg add ", command);
        var clean = command.IndexOf("cleanmgr.exe /sagerun:4277", StringComparison.Ordinal);
        Assert.True(clean > 0);
        foreach (var c in WindowsDiskCleanup.Categories)
        {
            var add = command.IndexOf($"reg add \"{WindowsDiskCleanup.VolumeCaches}\\{c}\" /v StateFlags4277 /t REG_DWORD /d 2 /f", StringComparison.Ordinal);
            var delete = command.IndexOf($"reg delete \"{WindowsDiskCleanup.VolumeCaches}\\{c}\" /v StateFlags4277 /f", StringComparison.Ordinal);
            Assert.True(add >= 0 && add < clean && delete > clean, c);
        }
        Assert.Equal(WindowsDiskCleanup.Categories.Count * 2 + 1, command.Split(" & ").Length);
    }

    [Fact]
    public void The_categories_are_ones_this_windows_knows()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches");
        var known = key!.GetSubKeyNames();
        // A category this Windows does not have is simply skipped by Disk Cleanup; most must exist.
        Assert.True(WindowsDiskCleanup.Categories.Count(c => known.Contains(c)) >= WindowsDiskCleanup.Categories.Count - 3);
    }
}
