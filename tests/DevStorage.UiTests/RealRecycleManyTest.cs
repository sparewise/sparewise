using DevStorage.Core.Cleanup;

namespace DevStorage.UiTests;

/// <summary>
/// The batch Recycle Bin call against the real Windows shell, on 250 generated files (two batches)
/// plus one held open, which must be left. Opt-in (DEVSTORAGE_REAL_BIN=1): it puts generated files
/// in this PC's Recycle Bin.
/// </summary>
public sealed class RealRecycleManyTest
{
    [Fact]
    public void Many_generated_files_go_to_the_real_bin_and_one_in_use_is_left()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_BIN"))) return;

        var folder = Path.Combine(Path.GetTempPath(), "ds-recyclemany-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var files = Enumerable.Range(0, 250).Select(i => Path.Combine(folder, $"junk{i}.tmp")).ToList();
        foreach (var f in files) File.WriteAllText(f, "generated");
        var busy = Path.Combine(folder, "busy.tmp");
        File.WriteAllText(busy, "held open");

        try
        {
            using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var gone = new Recycler().RecycleMany([.. files, busy]);

                Assert.Equal(250, gone.Count);
                Assert.DoesNotContain(busy, gone);
                Assert.All(files, f => Assert.False(File.Exists(f)));
                Assert.True(File.Exists(busy));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
