using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>The Drive map's search and file types answer from the map's own file list, and say so.</summary>
public sealed class FileIndexViewModelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static MainViewModel Vm(string root, bool memoryShort = false) =>
        new(new EmptyScanner(), null, new FakeClipboard())
        {
            SelectedMapDrive = root,
            MapHistoryFolder = Path.Combine(Path.GetTempPath(), "ds-maphist-" + Guid.NewGuid().ToString("N")),
            Rights = () => MainViewModel.AdminRights.None,   // the folder walk, whatever rights the test runs with
            AccessDatesTrusted = () => false,
            MemoryIsShort = () => memoryShort
        };

    [Fact]
    public async Task Search_and_types_use_the_map_and_can_be_read_again_from_disk()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("Videos/trip.mp4", 9000);
        s.CreateFile("Downloads/tool.zip", 4000);
        var vm = Vm(s.Root);
        await vm.MapDriveCommand.ExecuteAsync(null);
        Assert.NotNull(vm.MapFileIndex);
        Assert.Equal(2, vm.MapFileIndex!.Count);

        // A file added after the map is not in it: the status says where the answer came from.
        s.CreateFile("Videos/new.mp4", 7000);
        vm.FileSearchText = "type:video";
        await vm.SearchFilesCommand.ExecuteAsync(null);
        Assert.Equal(["trip.mp4"], vm.FoundFileRows.Select(r => r.Name));
        Assert.Contains("From the map made at", vm.FileSearchStatus);
        Assert.True(vm.CanSearchFromDisk);
        Assert.True(vm.SearchFromDiskCommand.CanExecute(null));

        await vm.SearchFromDiskCommand.ExecuteAsync(null);
        Assert.Equal(["trip.mp4", "new.mp4"], vm.FoundFileRows.Select(r => r.Name));
        Assert.Contains("Read from the disk now.", vm.FileSearchStatus);
        Assert.False(vm.CanSearchFromDisk);

        await vm.ShowFileTypesCommand.ExecuteAsync(null);
        Assert.Contains("From the map made at", vm.FileTypesStatus);
        Assert.Contains("2 files", vm.FileTypesStatus);
        Assert.True(vm.CanCountTypesFromDisk);
        await vm.CountTypesFromDiskCommand.ExecuteAsync(null);
        Assert.Contains("3 files", vm.FileTypesStatus);
        Assert.Contains("Read from the disk now.", vm.FileTypesStatus);
        Assert.False(vm.CanCountTypesFromDisk);
    }

    [Fact]
    public async Task Leaving_the_drive_map_or_short_memory_lets_the_file_list_go_and_search_lists_the_folder()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("a/big.iso", 5000);
        var vm = Vm(s.Root);
        vm.Navigate(AppSection.DriveMap);
        await vm.MapDriveCommand.ExecuteAsync(null);
        Assert.NotNull(vm.MapFileIndex);

        vm.Navigate(AppSection.Home);
        Assert.Null(vm.MapFileIndex);
        vm.FileSearchText = "*.iso";
        await vm.SearchFilesCommand.ExecuteAsync(null);
        Assert.Equal(["big.iso"], vm.FoundFileRows.Select(r => r.Name));
        Assert.Contains("Read from the disk now.", vm.FileSearchStatus);
        Assert.False(vm.CanSearchFromDisk);

        var tight = Vm(s.Root, memoryShort: true);
        await tight.MapDriveCommand.ExecuteAsync(null);
        Assert.Null(tight.MapFileIndex);
        Assert.True(tight.HasDriveMap);   // the map itself is unaffected
    }
}
