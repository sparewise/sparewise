using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// Drive maps for every kind of account, with fakes: nothing is elevated, no raw volume is read.
/// </summary>
public sealed class FastMapTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static SandboxDirectory Folders()
    {
        var s = new SandboxDirectory();
        s.CreateFile(@"games\big.bin", 8000);
        s.CreateFile(@"videos\clip.bin", 3000);
        return s;
    }

    private static MainViewModel Vm(SandboxDirectory s, MainViewModel.AdminRights rights, string history, string? cli = null,
        Func<string, string, Task<bool?>>? elevated = null) =>
        new(new EmptyScanner(), null, new FakeClipboard())
        {
            SelectedMapDrive = s.Root,
            MapHistoryFolder = history,
            MftSnapshotFolder = Path.Combine(s.Root, "no-snapshots"),   // never one another test or this PC left
            Rights = () => rights,
            CliPath = cli ?? Path.Combine(s.Root, "no-cli.exe"),
            RunElevated = elevated ?? ((_, _) => throw new InvalidOperationException("No prompt expected"))
        };

    [Fact]
    public void Only_an_account_that_can_approve_the_prompt_is_offered_a_fast_map()
    {
        using var s = Folders();
        var cli = s.CreateFile("sparewise.exe", 10);
        var history = Path.Combine(s.Root, "..", Guid.NewGuid().ToString("N"));

        Assert.False(Vm(s, MainViewModel.AdminRights.None, history, cli).CanOfferFastMap);      // standard user: never
        Assert.False(Vm(s, MainViewModel.AdminRights.Elevated, history, cli).CanOfferFastMap);  // already fast, no button needed
        Assert.True(Vm(s, MainViewModel.AdminRights.CanAsk, history, cli).CanOfferFastMap);
        Assert.False(Vm(s, MainViewModel.AdminRights.CanAsk, history).CanOfferFastMap);         // helper missing
    }

    [Fact]
    public async Task A_standard_user_maps_with_no_prompt_and_the_next_opening_shows_that_map_at_once()
    {
        using var s = Folders();
        var history = Path.Combine(s.Root, "..", Guid.NewGuid().ToString("N"));
        var vm = Vm(s, MainViewModel.AdminRights.None, history);

        await vm.MapDriveCommand.ExecuteAsync(null);   // the throwing RunElevated proves no prompt
        Assert.Equal(["games", "videos"], vm.DriveRows.Select(r => r.Name));

        var later = Vm(s, MainViewModel.AdminRights.None, history);
        later.AutoLoadSections = true;
        later.Navigate(AppSection.DriveMap);
        later.SelectedMapDrive = s.Root;
        // The map's colouring waits for the known locations, found in the background since the view model was made
        // (under a second; longer when the whole suite runs at once), so the poll allows for that.
        for (var i = 0; i < 250 && !later.HasDriveMap; i++) await Task.Delay(20);

        Assert.True(later.HasDriveMap, "the saved map did not show: " + later.DriveMapStatus);
        Assert.Equal(["games", "videos"], later.DriveRows.Select(r => r.Name));
        Assert.StartsWith("Your map from ", later.DriveMapStatus);
        Directory.Delete(history, true);
    }

    [Fact]
    public async Task Declining_the_prompt_maps_the_usual_way_and_says_why()
    {
        using var s = Folders();
        var history = Path.Combine(s.Root, "..", Guid.NewGuid().ToString("N"));
        var asked = 0;
        var vm = Vm(s, MainViewModel.AdminRights.CanAsk, history, s.CreateFile("sparewise.exe", 10),
            (_, _) => { asked++; return Task.FromResult<bool?>(null); });

        await vm.FastMapCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Equal(["games", "videos"], vm.DriveRows.Select(r => r.Name));
        Assert.EndsWith("Administrator permission was not given, so the drive was mapped the usual way.", vm.DriveMapStatus);
        Directory.Delete(history, true);
    }

    [Fact]
    public async Task Approving_the_prompt_shows_the_map_the_helper_saved()
    {
        using var s = Folders();
        var history = Path.Combine(s.Root, "..", Guid.NewGuid().ToString("N"));
        string? args = null;
        var vm = Vm(s, MainViewModel.AdminRights.CanAsk, history, s.CreateFile("sparewise.exe", 10), (_, a) =>
        {
            args = a;
            // Stands in for the elevated helper: writes the map file it was asked for.
            var save = a[(a.IndexOf("--save \"", StringComparison.Ordinal) + 8)..^1];
            FolderTreeFile.Save(FolderTreeBuilder.Build(s.Root), save);
            return Task.FromResult<bool?>(true);
        });

        await vm.FastMapCommand.ExecuteAsync(null);

        Assert.Contains($"map \"{s.Root.TrimEnd('\\')}\\.\" --fast --mft --save", args);   // no backslash before a closing quote
        Assert.Equal(["games", "videos"], vm.DriveRows.Select(r => r.Name));

        Assert.DoesNotContain("usual way", vm.DriveMapStatus);
        Directory.Delete(history, true);
    }
}
