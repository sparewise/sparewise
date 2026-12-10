using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class UnfinishedModelDownloadTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unfinished-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string File(string relative, int bytes, DateTime written)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        System.IO.File.SetLastWriteTimeUtc(path, written);
        return path;
    }

    [Fact]
    public void Stopped_downloads_a_day_old_are_found_in_both_tools()
    {
        var ollama = Path.Combine(_root, "ollama");
        var hub = Path.Combine(_root, "hub");
        File(@"ollama\blobs\sha256-abc-partial", 300, Now.AddDays(-3));
        File(@"ollama\blobs\sha256-abc-partial-0", 100, Now.AddDays(-3));
        File(@"hub\models--meta-llama--Llama-3.2-1B\blobs\0123.incomplete", 500, Now.AddDays(-2));

        var found = ModelInventory.UnfinishedDownloads(Now, ollama, hub);

        Assert.Equal(3, found.Count);
        Assert.Equal("meta-llama/Llama-3.2-1B", found[0].Model);
        Assert.Equal("Hugging Face", found[0].Tool);
        Assert.Equal(400, found.Where(f => f.Tool == "Ollama").Sum(f => f.Bytes));
        Assert.Contains("hf download meta-llama/Llama-3.2-1B", found[0].ResumeHint);
    }

    [Fact]
    public void A_download_still_running_and_finished_files_are_never_shown()
    {
        var ollama = Path.Combine(_root, "ollama");
        var hub = Path.Combine(_root, "hub");
        File(@"ollama\blobs\sha256-new-partial", 300, Now.AddHours(-2));                 // written two hours ago: may still be pulling
        File(@"ollama\blobs\sha256-done", 300, Now.AddDays(-30));                        // a finished blob
        File(@"hub\models--org--m\blobs\0456", 300, Now.AddDays(-30));                   // a finished Hugging Face blob
        File(@"hub\.locks\models--org--m\0456.incomplete", 300, Now.AddDays(-30));      // not a repository folder

        Assert.Empty(ModelInventory.UnfinishedDownloads(Now, ollama, hub));
    }

    [Fact]
    public void Missing_folders_find_nothing() =>
        Assert.Empty(ModelInventory.UnfinishedDownloads(Now, Path.Combine(_root, "none"), Path.Combine(_root, "none2")));
}
