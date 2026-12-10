using DevStorage.Core.Analysis;
using Xunit;

namespace DevStorage.Tests;

public sealed class ProjectModelCopiesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pmodels-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Write(string relative, byte fill, int bytes)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat(fill, bytes).ToArray());
        return path;
    }

    [Fact]
    public void A_model_copied_into_a_project_is_found_by_content()
    {
        var store = Write("store/blobs/sha256-x", 7, 4096);
        var copy = Write("projects/chat/models/llama.gguf", 7, 4096);
        Write("projects/chat/models/other.gguf", 8, 4096);           // same size, different content
        Write("projects/chat/notes.txt", 7, 4096);                   // not a model extension
        Write("projects/chat/node_modules/x/model.onnx", 7, 4096);   // build output is not looked into
        var stored = new List<ModelFile> { new("Ollama", "llama3", store, 4096, ModelInventory.Sha256Of(store)) };

        var found = ProjectModelCopies.Find(Path.Combine(_root, "projects"), stored, null, minimumBytes: 1000);

        var hit = Assert.Single(found);
        Assert.Equal(Path.GetFullPath(copy), hit.ProjectFile);
        Assert.Equal(("Ollama", "llama3"), (hit.Tool, hit.Model));
    }

    [Fact]
    public void Files_are_hashed_only_when_a_stored_model_has_their_size()
    {
        Write("projects/a/big.safetensors", 1, 5000);
        var hashed = new List<string>();
        var stored = new List<ModelFile> { new("Hugging Face", "m", Path.Combine(_root, "nowhere"), 6000, "abc") };
        ProjectModelCopies.Find(Path.Combine(_root, "projects"), stored, p => { hashed.Add(p); return "zzz"; }, minimumBytes: 1000);
        Assert.Empty(hashed);
    }
}
