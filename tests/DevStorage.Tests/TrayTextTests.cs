using DevStorage.App;

namespace DevStorage.Tests;

public sealed class TrayTextTests
{
    [Fact]
    public void The_tray_says_how_much_is_free_and_how_full()
    {
        const long GB = 1024L * 1024 * 1024;

        var text = BackgroundMonitor.TrayText(@"C:\", 430 * GB, 1000 * GB);

        Assert.Equal(@"Sparewise · C:\ 430.0 GB free (57% full)", text);
    }

    [Fact]
    public void The_tray_text_never_exceeds_the_windows_limit()
    {
        var text = BackgroundMonitor.TrayText(new string('X', 200), 1, 2);

        Assert.True(text.Length <= 63);
    }

    [Fact]
    public void Memory_is_a_second_line_when_it_fits()
    {
        const long GB = 1024L * 1024 * 1024;
        var text = BackgroundMonitor.TrayText(@"C:\", 430 * GB, 1000 * GB, 76);
        Assert.EndsWith("\nMemory 76% used", text);
        Assert.True(text.Length <= 63);
        Assert.DoesNotContain("Memory", BackgroundMonitor.TrayText(new string('X', 40), 1, 2, 76));   // no room: left out whole
    }

    [Fact]
    public void What_is_safe_to_clear_is_shown_when_it_matters_and_fits()
    {
        const long GB = 1024L * 1024 * 1024;
        var text = BackgroundMonitor.TrayText(@"C:\", 430 * GB, 1000 * GB, safeToClearBytes: 17 * GB);
        Assert.Contains("\n17.0 GB can be freed", text);
        Assert.True(text.Length <= 63);
        Assert.DoesNotContain("can be freed", BackgroundMonitor.TrayText(@"C:\", 430 * GB, 1000 * GB, safeToClearBytes: 50L * 1024 * 1024));
    }
}
