using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Ollama blobs no manifest names: counted from metadata, never when a manifest cannot be read.</summary>
public sealed class OllamaUnusedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ollama-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = DateTime.UtcNow;

    public OllamaUnusedTests()
    {
        var manifest = Path.Combine(_root, "manifests", "registry.ollama.ai", "library", "llama3", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, """{"config":{"digest":"sha256:cfg"},"layers":[{"digest":"sha256:weights"}]}""");
        Blob("sha256-cfg", 10, old: true);
        Blob("sha256-weights", 1000, old: true);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Blob(string name, long bytes, bool old)
    {
        var path = Path.Combine(_root, "blobs", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var f = File.Create(path)) f.SetLength(bytes);
        if (old) File.SetLastWriteTimeUtc(path, Now.AddDays(-3));
    }

    [Fact]
    public void Files_the_models_use_and_their_config_are_not_counted()
    {
        Assert.Equal((0, 0L), ModelInventory.OllamaUnused(Now, _root));
    }

    [Fact]
    public void An_old_blob_no_manifest_names_is_counted_but_not_partial_or_recent_ones()
    {
        Blob("sha256-gone", 500, old: true);
        Blob("sha256-new-partial", 700, old: true);
        Blob("sha256-justwritten", 900, old: false);
        Assert.Equal((1, 500L), ModelInventory.OllamaUnused(Now, _root));
    }

    [Fact]
    public void A_manifest_that_cannot_be_read_means_nothing_is_reported()
    {
        Blob("sha256-gone", 500, old: true);
        var broken = Path.Combine(_root, "manifests", "registry.ollama.ai", "library", "qwen", "latest");
        Directory.CreateDirectory(Path.GetDirectoryName(broken)!);
        File.WriteAllText(broken, "{ not json");
        Assert.Equal((0, 0L), ModelInventory.OllamaUnused(Now, _root));
    }
}
