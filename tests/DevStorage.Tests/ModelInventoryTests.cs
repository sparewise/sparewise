using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Ollama and Hugging Face layouts recreated in a sandbox.</summary>
public sealed class ModelInventoryTests
{
    [Fact]
    public void Ollama_models_are_listed_with_size_last_use_and_remove_command()
    {
        using var s = new SandboxDirectory();
        var root = Path.Combine(s.Root, "ollama");
        var weights = s.CreateFile(Path.Combine("ollama", "blobs", "sha256-aaa"), 5000);
        s.CreateFile(Path.Combine("ollama", "blobs", "sha256-bbb"), 100);
        var longAgo = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(weights, longAgo);
        File.SetLastWriteTimeUtc(weights, longAgo);

        var manifest = Path.Combine(root, "manifests", "registry.ollama.ai", "library", "llama3", "8b");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest,
            """{"layers":[{"digest":"sha256:aaa","size":5000},{"digest":"sha256:bbb","size":100}]}""");

        var model = Assert.Single(ModelInventory.Ollama(root));

        Assert.Equal("llama3:8b", model.Name);
        Assert.Equal(5100, model.Bytes);
        Assert.Equal(longAgo, model.LastUsedUtc);
        Assert.Equal("ollama rm llama3:8b", model.RemoveCommand);
        Assert.Equal(longAgo, File.GetLastAccessTimeUtc(weights));   // reading did not touch it
    }

    [Fact]
    public void Ollama_tags_of_one_model_say_they_share_files_and_what_removing_one_frees()
    {
        using var s = new SandboxDirectory();
        var root = Path.Combine(s.Root, "ollama");
        s.CreateFile(Path.Combine("ollama", "blobs", "sha256-w"), 5000);    // the weights, shared
        s.CreateFile(Path.Combine("ollama", "blobs", "sha256-p1"), 10);     // each tag's own parameters
        s.CreateFile(Path.Combine("ollama", "blobs", "sha256-p2"), 20);
        s.CreateFile(Path.Combine("ollama", "blobs", "sha256-x"), 900);     // another model entirely
        void Manifest(string model, string tag, params string[] digests)
        {
            var path = Path.Combine(root, "manifests", "registry.ollama.ai", "library", model, tag);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"layers\":[" + string.Join(",", digests.Select(d => $"{{\"digest\":\"sha256:{d}\"}}")) + "]}");
        }
        Manifest("llama3", "latest", "w", "p1");
        Manifest("llama3", "8b", "w", "p2");
        Manifest("phi", "mini", "x");

        var models = ModelInventory.Ollama(root).ToDictionary(m => m.Name);

        Assert.Equal(5010, models["llama3:latest"].Bytes);                     // still everything it needs
        Assert.Equal(["llama3:8b"], models["llama3:latest"].SharedWith);
        Assert.Equal(10, models["llama3:latest"].FreedIfRemovedBytes);        // only its own file
        Assert.Equal(20, models["llama3:8b"].FreedIfRemovedBytes);
        Assert.Empty(models["phi:mini"].SharedWith);
        Assert.Equal(900, models["phi:mini"].FreedIfRemovedBytes);
    }

    [Fact]
    public void Hugging_Face_repositories_are_listed_by_name()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("hub", "models--org--tiny-model", "blobs", "abc"), 3000);
        s.CreateDirectory(Path.Combine("hub", "datasets--org--data", "blobs"));

        var model = Assert.Single(ModelInventory.HuggingFace(Path.Combine(s.Root, "hub")));

        Assert.Equal("org/tiny-model", model.Name);
        Assert.Equal(3000, model.Bytes);
    }

    [Fact]
    public void Missing_folders_give_no_models()
    {
        using var s = new SandboxDirectory();
        Assert.Empty(ModelInventory.Analyse(Path.Combine(s.Root, "x"), Path.Combine(s.Root, "y"), [Path.Combine(s.Root, "z")]));
    }

    [Fact]
    public void Files_copied_into_snapshots_are_counted_when_blobs_is_empty()
    {
        // Hugging Face on Windows without symbolic links copies files into snapshots.
        using var s = new SandboxDirectory();
        s.CreateDirectory(Path.Combine("hub", "models--org--big", "blobs"));
        s.CreateFile(Path.Combine("hub", "models--org--big", "snapshots", "abc123", "model.safetensors"), 8000);

        var model = Assert.Single(ModelInventory.HuggingFace(Path.Combine(s.Root, "hub")));

        Assert.Equal(8000, model.Bytes);
    }

    [Fact]
    public void Older_Hugging_Face_revisions_are_counted_and_the_current_one_is_not()
    {
        // Files copied into snapshots (no links): a model updated twice keeps two older revisions.
        using var s = new SandboxDirectory();
        var repo = Path.Combine("hub", "models--org--updated");
        s.CreateFile(Path.Combine(repo, "refs", "main"), 0);
        File.WriteAllText(Path.Combine(s.Root, repo, "refs", "main"), "new3\n");
        s.CreateFile(Path.Combine(repo, "snapshots", "new3", "model.safetensors"), 9000);
        s.CreateFile(Path.Combine(repo, "snapshots", "old1", "model.safetensors"), 7000);
        s.CreateFile(Path.Combine(repo, "snapshots", "old2", "model.safetensors"), 8000);

        var model = Assert.Single(ModelInventory.HuggingFace(Path.Combine(s.Root, "hub")));

        Assert.Equal(2, model.OldVersions);
        Assert.Equal(15000, model.OldVersionsBytes);
    }

    [Fact]
    public void With_links_a_file_the_current_revision_shares_is_not_counted_as_old()
    {
        using var s = new SandboxDirectory();
        var repo = Path.Combine(s.Root, "hub", "models--org--linked");
        var shared = s.CreateFile(Path.Combine("hub", "models--org--linked", "blobs", "shared"), 4000);   // tokenizer, same in both
        var oldWeights = s.CreateFile(Path.Combine("hub", "models--org--linked", "blobs", "oldw"), 7000);
        var newWeights = s.CreateFile(Path.Combine("hub", "models--org--linked", "blobs", "neww"), 9000);
        Directory.CreateDirectory(Path.Combine(repo, "refs"));
        File.WriteAllText(Path.Combine(repo, "refs", "main"), "new");
        try
        {
            foreach (var (rev, file, blob) in new[] { ("new", "tokenizer.json", shared), ("new", "model.bin", newWeights), ("old", "tokenizer.json", shared), ("old", "model.bin", oldWeights) })
            {
                Directory.CreateDirectory(Path.Combine(repo, "snapshots", rev));
                File.CreateSymbolicLink(Path.Combine(repo, "snapshots", rev, file), blob);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;   // this machine does not allow symbolic links without administrator rights
        }

        var model = Assert.Single(ModelInventory.HuggingFace(Path.Combine(s.Root, "hub")));
        Assert.Equal(1, model.OldVersions);
        Assert.Equal(7000, model.OldVersionsBytes);   // only the old weights; the shared tokenizer stays with the current one
    }

    [Fact]
    public void Without_refs_main_no_revision_is_called_old()
    {
        using var s = new SandboxDirectory();
        var repo = Path.Combine("hub", "models--org--unknown");
        s.CreateFile(Path.Combine(repo, "snapshots", "a", "model.safetensors"), 100);
        s.CreateFile(Path.Combine(repo, "snapshots", "b", "model.safetensors"), 100);

        Assert.Equal(0, Assert.Single(ModelInventory.HuggingFace(Path.Combine(s.Root, "hub"))).OldVersions);
    }
}
