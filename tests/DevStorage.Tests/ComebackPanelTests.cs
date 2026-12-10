using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>The "Can it come back?" card on a generated drive, through the window's own logic.</summary>
public sealed class ComebackPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public async Task Checking_the_drive_shows_four_parts_that_add_up_and_each_opens_its_page()
    {
        using var d = new SandboxDirectory();
        d.CreateFile("Windows/System32/kernel.dll", 2_000_000);
        d.CreateFile("Program Files/Editor/editor.exe", 3_000_000);
        d.CreateFile("Apps/Player/player.exe", 1_000_000);
        d.CreateFile("Users/pat/code/shop/node_modules/react/index.js", 500_000);
        d.CreateFile("Users/pat/Pictures/beach.jpg", 4_000_000);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            ComebackDrive = d.Root,
            DownloadsFolder = Path.Combine(d.Root, "Users", "pat", "Downloads"),   // never the owner's
            PersonalFolders = () => [("Pictures", Path.Combine(d.Root, "Users", "pat", "Pictures")), ("Desktop", Path.Combine(d.Root, "Users", "pat", "OneDrive", "Desktop"))],
            OneDriveRoots = () => [Path.Combine(d.Root, "Users", "pat", "OneDrive")],
            FileHistoryLastBackup = () => null,
            ListGames = () => [],
            ListNpm = () => [],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>(
                [new InstalledApp("Player", null, null, 1_000_000, true, null, null, Path.Combine(d.Root, "Apps", "Player"), null, false)])
        };

        await vm.CheckComebackCommand.ExecuteAsync(null);

        Assert.True(vm.HasComeback);
        Assert.Equal(["Rebuilds itself", "Can be downloaded again", "Windows itself", "Exists only here"], vm.ComebackParts.Select(p => p.Label));
        Assert.Equal(["488.3 KB", "3.8 MB", "1.9 MB", "3.8 MB"], vm.ComebackParts.Select(p => p.Size));
        Assert.Equal(1.0, vm.ComebackParts.Sum(p => p.Share), 6);
        Assert.Contains("Nothing was changed", vm.ComebackStatus);
        Assert.Equal("No backup the app can see: Pictures (3.8 MB). Backed up by OneDrive: Desktop.", vm.BackupStatus);

        vm.OpenComebackPartCommand.Execute(vm.ComebackParts.Single(p => p.Kind == Comeback.OnlyHere));
        Assert.Equal(AppSection.DriveMap, vm.Section);
        vm.OpenComebackPartCommand.Execute(vm.ComebackParts.Single(p => p.Kind == Comeback.Downloadable));
        Assert.Equal(AppSection.Apps, vm.Section);
    }
}
