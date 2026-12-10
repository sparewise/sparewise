using System.Security.Cryptography;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>LM Studio models, and the same weights kept by two tools, on generated files laid out as each tool does.</summary>
public sealed class ModelDuplicateTests
{
    private static byte[] Weights(int bytes, byte seed) => Enumerable.Range(0, bytes).Select(i => (byte)(i * 31 + seed)).ToArray();

    private static string Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    [Fact]
    public void LM_Studio_models_are_listed_by_publisher_and_name_with_its_own_route()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("lms", "lmstudio-community", "Qwen-7B-GGUF", "qwen-7b-q4.gguf"), 7000);
        s.CreateFile(Path.Combine("lms", "lmstudio-community", "Qwen-7B-GGUF", "README.md"), 50);   // not weights
        s.CreateFile(Path.Combine("lms", "empty-publisher", "nothing", "notes.txt"), 10);

        var models = ModelInventory.LmStudio([Path.Combine(s.Root, "lms")]).ToList();

        var m = Assert.Single(models);
        Assert.Equal("LM Studio", m.Tool);
        Assert.Equal("lmstudio-community/Qwen-7B-GGUF", m.Name);
        Assert.Equal(7000, m.Bytes);
        Assert.StartsWith("LM Studio:", m.RemoveCommand);
    }

    [Fact]
    public void The_same_weights_in_Ollama_and_LM_Studio_are_reported_on_both_and_a_different_file_is_not()
    {
        using var s = new SandboxDirectory();
        var same = Weights(4096, 7);
        var other = Weights(4096, 9);   // same size, different bytes

        // Ollama: the blob's name is its SHA-256.
        var ollama = Path.Combine(s.Root, "ollama");
        Directory.CreateDirectory(Path.Combine(ollama, "blobs"));
        File.WriteAllBytes(Path.Combine(ollama, "blobs", "sha256-" + Hex(same)), same);
        var manifest = Path.Combine(ollama, "manifests", "registry.ollama.ai", "library", "qwen", "7b");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, "{\"layers\":[{\"digest\":\"sha256:" + Hex(same) + "\"}]}");

        // LM Studio: a plain .gguf, hashed only because its size matches.
        var lms = Path.Combine(s.Root, "lms");
        Directory.CreateDirectory(Path.Combine(lms, "pub", "qwen-gguf"));
        File.WriteAllBytes(Path.Combine(lms, "pub", "qwen-gguf", "qwen.gguf"), same);
        Directory.CreateDirectory(Path.Combine(lms, "pub", "lookalike"));
        File.WriteAllBytes(Path.Combine(lms, "pub", "lookalike", "other.gguf"), other);

        var models = ModelInventory.Ollama(ollama).Concat(ModelInventory.LmStudio([lms])).ToList();
        var files = ModelInventory.OllamaFiles(ollama).Concat(ModelInventory.LmStudioFiles([lms])).ToList();
        var result = ModelInventory.WithDuplicates(models, files, minimumBytes: 1024).ToList();

        var inOllama = result.Single(m => m.Tool == "Ollama");
        var inLms = result.Single(m => m.Name == "pub/qwen-gguf");
        Assert.Equal(["LM Studio: pub/qwen-gguf"], inOllama.AlsoIn);
        Assert.Equal(["Ollama: qwen:7b"], inLms.AlsoIn);
        Assert.Equal(4096, inOllama.DuplicateBytes);
        Assert.Empty(result.Single(m => m.Name == "pub/lookalike").AlsoIn);
    }

    [Fact]
    public void Small_files_and_files_in_one_tool_only_are_never_compared()
    {
        var models = new List<LocalModel> { new("Ollama", "a:1", 10, null, "ollama rm a:1") };
        var files = new List<ModelFile> { new("Ollama", "a:1", "x", 10, "h"), new("LM Studio", "p/a", "y", 10, "h") };
        Assert.Empty(ModelInventory.WithDuplicates(models, files).Single().AlsoIn);   // under the 256 MB minimum
    }
}
