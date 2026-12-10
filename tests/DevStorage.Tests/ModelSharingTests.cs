using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class ModelSharingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "share-" + Guid.NewGuid().ToString("N"));

    public ModelSharingTests() => Directory.CreateDirectory(_root);

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private string Write(string name, byte fill, int size = 4096)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat(fill, size).ToArray());
        return path;
    }

    [Fact]
    public void Identical_weights_in_two_tools_pair_with_the_Ollama_copy_kept()
    {
        var a = Write(@"ollama\sha256-x", 7);
        var b = Write(@"lm\model.gguf", 7);
        var c = Write(@"lm\other.gguf", 8);

        var pairs = ModelSharing.Pair(
        [
            new ModelFile("Ollama", "llama3", a, 4096, null),
            new ModelFile("LM Studio", "pub/llama3", b, 4096, null),
            new ModelFile("LM Studio", "pub/other", c, 4096, null),
        ], minimumBytes: 1);

        var pair = Assert.Single(pairs);
        Assert.Equal(a, pair.KeepPath);
        Assert.Equal(b, pair.LinkPath);
    }

    [Fact]
    public void Sharing_keeps_both_names_with_the_same_bytes_and_undo_separates_them_again()
    {
        if (!OperatingSystem.IsWindows()) return;
        var keep = Write(@"ollama\sha256-x", 5);
        var link = Write(@"lm\model.gguf", 5);
        var log = Path.Combine(_root, "links.jsonl");
        var copy = Assert.Single(ModelSharing.Pair(
            [new ModelFile("Ollama", "m", keep, 4096, null), new ModelFile("LM Studio", "m", link, 4096, null)], minimumBytes: 1));

        Assert.Null(ModelSharing.Share(copy, "run1", log));

        Assert.True(ModelSharing.AlreadyLinked(keep, link));
        Assert.Equal(File.ReadAllBytes(keep), File.ReadAllBytes(link));
        Assert.Equal("already shared", ModelSharing.Share(copy, "run2", log));

        var recorded = Assert.Single(ModelSharing.ReadLog(log));
        Assert.Null(ModelSharing.Unshare(recorded));
        Assert.False(ModelSharing.AlreadyLinked(keep, link));
        Assert.Equal(File.ReadAllBytes(keep), File.ReadAllBytes(link));
    }

    [Fact]
    public void A_file_that_changed_since_it_was_found_is_left_alone()
    {
        if (!OperatingSystem.IsWindows()) return;
        var keep = Write(@"ollama\sha256-x", 5);
        var link = Write(@"lm\model.gguf", 5);
        var copy = Assert.Single(ModelSharing.Pair(
            [new ModelFile("Ollama", "m", keep, 4096, null), new ModelFile("LM Studio", "m", link, 4096, null)], minimumBytes: 1));
        File.WriteAllBytes(link, Enumerable.Repeat((byte)9, 4096).ToArray());

        Assert.Equal("the files are no longer identical", ModelSharing.Share(copy, "run", Path.Combine(_root, "l.jsonl")));
        Assert.False(ModelSharing.AlreadyLinked(keep, link));
        Assert.All(File.ReadAllBytes(link), b => Assert.Equal(9, b));
    }

    [Fact]
    public void A_model_open_in_a_running_program_is_not_touched()
    {
        if (!OperatingSystem.IsWindows()) return;
        var keep = Write(@"ollama\sha256-x", 5);
        var link = Write(@"lm\model.gguf", 5);
        var copy = Assert.Single(ModelSharing.Pair(
            [new ModelFile("Ollama", "m", keep, 4096, null), new ModelFile("LM Studio", "m", link, 4096, null)], minimumBytes: 1));

        using (new FileStream(link, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Contains("running program", ModelSharing.Share(copy, "run", Path.Combine(_root, "l.jsonl")));

        Assert.False(ModelSharing.AlreadyLinked(keep, link));
    }
    [Fact]
    public void The_share_log_reads_lines_the_old_serializer_wrote_and_writes_the_same_shape()
    {
        var link = new ModelLink("run-1", new DateTime(2026, 10, 10, 21, 0, 0, DateTimeKind.Utc), @"C:\keep\m.gguf", @"C:\link\m.gguf", 4_294_967_296, "ab12");
        var log = Path.Combine(_root, "old.jsonl");

        // A log written before the change, by the reflection serializer, still reads back field for field.
        File.WriteAllText(log, System.Text.Json.JsonSerializer.Serialize(link) + Environment.NewLine + "not json" + Environment.NewLine);
        Assert.Equal(link, Assert.Single(ModelSharing.ReadLog(log)));

        // And a new line has the same property names and values the old one had.
        var oldShape = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(link)).RootElement;
        var newShape = System.Text.Json.JsonDocument.Parse(ModelSharing.Line(link)).RootElement;
        foreach (var p in oldShape.EnumerateObject())
            Assert.Equal(p.Value.ToString(), newShape.GetProperty(p.Name).ToString());
    }
    [Fact]
    public void A_temporary_file_that_cannot_be_removed_is_named_in_the_message()
    {
        var stuck = Write("stuck.sparewise-copy", 5);
        using var held = new FileStream(stuck, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Contains(stuck, ModelSharing.Leftover(stuck));

        held.Dispose();
        Assert.Equal("", ModelSharing.Leftover(stuck));
        Assert.False(File.Exists(stuck));
    }
}
