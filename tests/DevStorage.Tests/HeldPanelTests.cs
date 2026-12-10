using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>The undo window on the Free space page, on generated folders in a sandbox undo window.</summary>
public sealed class HeldPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static (MainViewModel Vm, UndoWindow Undo) Build(SandboxDirectory s)
    {
        var undo = new UndoWindow(Path.Combine(s.Root, "undo"));
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            AutoLoadSections = true,
            OpenUndoWindow = () => new UndoWindow(Path.Combine(s.Root, "undo")),
            ListMoveTargets = () => [],
            ListWsl = () => [],
            ListDockerDisks = () => []
        };
        return (vm, undo);
    }

    [Fact]
    public void Set_aside_items_are_listed_and_put_back_one_by_one()
    {
        using var s = new SandboxDirectory();
        var (vm, undo) = Build(s);
        var cache = Path.GetDirectoryName(s.CreateFile(Path.Combine("cache", "a.bin"), 3000))!;
        Assert.True(undo.Hold(cache, "Test cache", 3000).Held);
        Assert.False(Directory.Exists(cache));

        vm.Navigate(AppSection.FreeSpace);
        var row = Assert.Single(vm.HeldRows);
        Assert.True(vm.HasHeld);
        Assert.Equal("Test cache", row.Name);
        Assert.Contains("put back any time until", row.Detail);

        vm.PutBackCommand.Execute(row);

        Assert.True(File.Exists(Path.Combine(cache, "a.bin")));      // exactly where it was
        Assert.Empty(vm.HeldRows);
        Assert.False(vm.HasHeld);
        Assert.Equal("Test cache is back where it was.", vm.HeldStatus);
    }

    [Fact]
    public void A_hold_a_crash_interrupted_shows_in_the_window_and_comes_back_whole()
    {
        using var s = new SandboxDirectory();
        var (vm, undo) = Build(s);
        var cache = Path.GetDirectoryName(s.CreateFile(Path.Combine("cache", "a.bin"), 3000))!;
        var held = undo.Hold(cache, "Test cache", 3000);
        // The power went off before the hold was marked done: the manifest still says Moving.
        var manifest = Path.Combine(s.Root, "undo", "manifests", held.Item!.Id + ".json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"Held\"", "\"Moving\""));

        vm.Navigate(AppSection.FreeSpace);                      // the window settles it before listing

        var row = Assert.Single(vm.HeldRows);
        vm.PutBackCommand.Execute(row);
        Assert.True(File.Exists(Path.Combine(cache, "a.bin")));
    }

    [Fact]
    public void Nothing_is_overwritten_when_the_program_has_rebuilt_the_folder()
    {
        using var s = new SandboxDirectory();
        var (vm, undo) = Build(s);
        var cache = Path.GetDirectoryName(s.CreateFile(Path.Combine("cache", "old.bin"), 3000))!;
        Assert.True(undo.Hold(cache, "Test cache", 3000).Held);
        s.CreateFile(Path.Combine("cache", "new.bin"), 10);          // the tool made a new cache meanwhile

        vm.Navigate(AppSection.FreeSpace);
        vm.PutBackAllCommand.Execute(null);

        Assert.True(File.Exists(Path.Combine(cache, "new.bin")));
        Assert.False(File.Exists(Path.Combine(cache, "old.bin")));
        Assert.Contains("Nothing was overwritten", vm.HeldStatus);
        Assert.Single(vm.HeldRows);                                   // still set aside, still recoverable
    }
}
