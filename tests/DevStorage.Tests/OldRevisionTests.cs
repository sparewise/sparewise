using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class OldRevisionTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "hf-" + Guid.NewGuid().ToString("N"), "models--org--model");

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_repo)!, recursive: true);

    private void Put(string relative, int bytes = 100)
    {
        var path = Path.Combine(_repo, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    [Fact]
    public void Old_snapshots_are_listed_and_the_current_one_never_is()
    {
        Put(@"refs\main");
        File.WriteAllText(Path.Combine(_repo, "refs", "main"), "new1");
        Put(@"snapshots\new1\model.safetensors");
        Put(@"snapshots\old1\model.safetensors");
        Put(@"snapshots\old1\config.json");

        var files = ModelInventory.OldRevisionFiles(_repo);

        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.Contains(@"\old1\", f));

        var undo = new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(Path.GetDirectoryName(_repo)!, "undo"), new NoBin());
        var held = undo.HoldFiles(_repo, files, "old versions");
        Assert.True(held.Held);
        Assert.True(File.Exists(Path.Combine(_repo, "snapshots", "new1", "model.safetensors")));
        Assert.True(undo.Restore(held.Item!.Id).Restored);
        Assert.True(File.Exists(Path.Combine(_repo, "snapshots", "old1", "config.json")));
    }

    [Fact]
    public void Without_a_current_revision_nothing_is_called_old()
    {
        Put(@"snapshots\a\model.safetensors");
        Put(@"snapshots\b\model.safetensors");
        Assert.Empty(ModelInventory.OldRevisionFiles(_repo));
    }
}
