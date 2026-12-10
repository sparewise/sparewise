using System.Diagnostics;
using DevStorage.Core.Cleanup;

namespace DevStorage.UiTests;

/// <summary>
/// Proves the real Recycle Bin (the Windows shell, which the window's Delete
/// uses) moves a junction as a link and never touches what it points at.
/// Every other link test uses a stand-in bin.
///
/// Opt-in via DEVSTORAGE_REAL_BIN: it leaves one small, test-created folder in
/// the real Recycle Bin (nothing else is touched, and the bin is not emptied).
/// </summary>
public sealed class RealRecycleBinJunctionTest
{
    [Fact]
    public void Recycling_a_folder_with_a_junction_leaves_the_target_intact()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_BIN"))) return;

        var root = Path.Combine(Path.GetTempPath(), "ds-bin-junction-" + Guid.NewGuid().ToString("N"));
        var precious = Path.Combine(root, "precious");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(precious);
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(precious, "work.txt"), "irreplaceable");
        File.WriteAllText(Path.Combine(cache, "cached.bin"), "regenerates");

        using (var p = Process.Start(new ProcessStartInfo("cmd.exe")
               {
                   ArgumentList = { "/c", "mklink", "/J", Path.Combine(cache, "link"), precious },
                   UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
               })!)
        {
            p.WaitForExit(10_000);
        }
        Assert.True(Directory.Exists(Path.Combine(cache, "link")), "Could not create the junction.");

        try
        {
            var recycled = new Recycler().TryRecycle(cache);

            Assert.True(recycled, "The real Recycle Bin did not take the folder.");
            Assert.False(Directory.Exists(cache));
            Assert.True(File.Exists(Path.Combine(precious, "work.txt")),
                "The Recycle Bin followed the junction and removed the target's contents.");
            Assert.Equal("irreplaceable", File.ReadAllText(Path.Combine(precious, "work.txt")));
        }
        finally
        {
            SafeTreeDelete.Delete(root);
        }
    }
}
