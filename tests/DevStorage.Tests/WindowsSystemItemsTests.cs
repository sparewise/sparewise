using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class WindowsSystemItemsTests
{
    [Fact]
    public void Each_item_found_on_a_generated_drive_is_sized_and_routed_to_Windows_own_tool()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("hiberfil.sys", 8000);
        s.CreateFile("pagefile.sys", 3000);
        s.CreateFile("Windows.old/Windows/System32/big.dll", 20000);
        s.CreateFile("Windows/SoftwareDistribution/Download/abc/update.cab", 5000);
        var windows = Path.Combine(s.Root, "Windows");

        var items = WindowsSystemItems.Read(s.Root, windows, recycleBinBytes: 1500);

        Assert.Equal(["windows-old", "hibernation", "windows-update-downloads", "page-file", "recycle-bin"], items.Select(i => i.Id));

        var old = items.Single(i => i.Id == "windows-old");
        Assert.Equal(20000, old.SizeBytes);
        Assert.Equal("ms-settings:storagepolicies", old.Route);

        var hiber = items.Single(i => i.Id == "hibernation");
        Assert.Equal(8000, hiber.SizeBytes);
        Assert.Equal(SystemRouteKind.AdminCommand, hiber.RouteKind);
        Assert.Equal("powercfg /hibernate off", hiber.Route);

        Assert.Equal(SystemRouteKind.InformationOnly, items.Single(i => i.Id == "page-file").RouteKind);
        Assert.Equal(1500, items.Single(i => i.Id == "recycle-bin").SizeBytes);
    }

    [Fact]
    public void Nothing_is_listed_when_nothing_is_there_and_nothing_changes()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("ordinary.txt", 10);
        var before = Directory.GetFileSystemEntries(s.Root, "*", SearchOption.AllDirectories).Order().ToList();

        var items = WindowsSystemItems.Read(s.Root, Path.Combine(s.Root, "Windows"), recycleBinBytes: 0);

        Assert.Empty(items);
        Assert.Equal(before, Directory.GetFileSystemEntries(s.Root, "*", SearchOption.AllDirectories).Order().ToList());
    }

    [Fact]
    public void An_empty_update_download_folder_is_not_listed()
    {
        using var s = new SandboxDirectory();
        s.CreateDirectory("Windows/SoftwareDistribution/Download");

        Assert.Empty(WindowsSystemItems.Read(s.Root, Path.Combine(s.Root, "Windows"), null));
    }

    [Fact]
    public void The_thumbnail_cache_and_all_user_error_reports_are_found_and_routed_to_Disk_Cleanup()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("local/Microsoft/Windows/Explorer/thumbcache_256.db", 4000);
        s.CreateFile("local/Microsoft/Windows/Explorer/iconcache_32.db", 1000);
        s.CreateFile("local/Microsoft/Windows/Explorer/other.db", 9000);
        s.CreateFile("data/Microsoft/Windows/WER/ReportArchive/r1/Report.wer", 2500);

        var items = WindowsSystemItems.Read(s.Root, Path.Combine(s.Root, "Windows"), null,
            localAppData: Path.Combine(s.Root, "local"), programData: Path.Combine(s.Root, "data"));

        var thumbs = items.Single(i => i.Id == "thumbnail-cache");
        Assert.Equal(5000, thumbs.SizeBytes);   // thumbcache and iconcache only
        Assert.Equal("cleanmgr.exe", thumbs.Route);
        Assert.Equal(2500, items.Single(i => i.Id == "system-error-reports").SizeBytes);
    }

    [Fact]
    public void The_recycle_bin_size_comes_from_Windows()
    {
        if (!OperatingSystem.IsWindows()) return;

        var bytes = WindowsSystemItems.RecycleBinBytes();

        Assert.NotNull(bytes);
        Assert.True(bytes >= 0);
    }
}
