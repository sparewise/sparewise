using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>"Move to the Recycle Bin now" on a set-aside item: to the bin, never permanent; kept when the bin refuses.</summary>
public sealed class HeldToRecycleBinTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "held-bin-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private sealed class Bin(bool accepts) : IRecycler
    {
        public List<string> Taken { get; } = [];
        public bool TryRecycle(string path)
        {
            if (!accepts) return false;
            Taken.Add(path);
            Directory.Delete(path, recursive: true);
            return true;
        }
    }

    private (UndoWindow Undo, string Id) HoldOne(IRecycler bin)
    {
        var cache = Path.Combine(_root, "cache");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "a.bin"), "x");
        var undo = new UndoWindow(Path.Combine(_root, "undo"), bin);
        var held = undo.Hold(cache, "cache", 1);
        Assert.True(held.Held, held.Error);
        return (undo, held.Item!.Id);
    }

    [Fact]
    public void It_goes_to_the_bin_and_is_no_longer_set_aside()
    {
        var bin = new Bin(accepts: true);
        var (undo, id) = HoldOne(bin);
        Assert.True(undo.ToRecycleBin(id));
        Assert.Single(bin.Taken);
        Assert.DoesNotContain(undo.List(), i => i.Id == id);
    }

    [Fact]
    public void Uninstall_puts_items_back_and_recycles_one_the_program_rebuilt()
    {
        var bin = new Bin(accepts: true);
        var (undo, _) = HoldOne(bin);
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "b.bin"), "y");
        Assert.True(undo.Hold(other, "other", 1).Held);
        Directory.CreateDirectory(other);                        // the program made a new one in its place
        File.WriteAllText(Path.Combine(other, "new.bin"), "z");

        var (back, recycled, left) = undo.EmptyForUninstall();

        Assert.Equal((1, 1, 0), (back, recycled, left));
        Assert.True(File.Exists(Path.Combine(_root, "cache", "a.bin")));
        Assert.Empty(undo.List());
    }

    [Fact]
    public void When_the_bin_refuses_it_stays_set_aside_and_can_be_put_back()
    {
        var (undo, id) = HoldOne(new Bin(accepts: false));
        Assert.False(undo.ToRecycleBin(id));
        Assert.True(undo.Restore(id).Restored);
    }
}
