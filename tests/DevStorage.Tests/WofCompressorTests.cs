using System.Security.Cryptography;
using DevStorage.Core.Compression;

namespace DevStorage.Tests;

/// <summary>
/// Compression runs the real compact.exe, but only on files these tests create
/// in a sandbox. Content is checked byte for byte after compress and decompress.
/// </summary>
public sealed class WofCompressorTests
{
    private static string Text(int kb) =>
        string.Concat(Enumerable.Repeat("const value = computeSomething(input, options); // repeated source text\n", kb * 16));

    private static byte[] Hash(string file) => SHA256.HashData(File.ReadAllBytes(file));

    [Fact]
    public void Text_is_estimated_as_compressible_and_random_data_is_not()
    {
        using var s = new SandboxDirectory();
        var text = s.CreateDirectory("text");
        File.WriteAllText(Path.Combine(text, "a.js"), Text(256));

        var random = s.CreateDirectory("random");
        File.WriteAllBytes(Path.Combine(random, "blob.bin"), RandomNumberGenerator.GetBytes(256 * 1024));

        Assert.True(WofCompressor.Estimate(text).SavingFraction > 0.5);
        Assert.True(WofCompressor.Estimate(random).SavingFraction < 0.05);
    }

    [Fact]
    public void Estimating_does_not_change_access_times()
    {
        using var s = new SandboxDirectory();
        var dir = s.CreateDirectory("text");
        var file = Path.Combine(dir, "a.js");
        File.WriteAllText(file, Text(64));
        var longAgo = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, longAgo);

        WofCompressor.Estimate(dir);

        Assert.Equal(longAgo, File.GetLastAccessTimeUtc(file));
    }

    [Fact]
    public void Compress_saves_space_keeps_content_identical_and_is_reversible()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var s = new SandboxDirectory();
        var dir = s.CreateDirectory("tool");
        var file = Path.Combine(dir, "lib.js");
        File.WriteAllText(file, Text(1024));        // 1 MB of compressible text
        var original = Hash(file);

        var compressed = WofCompressor.Compress(dir);

        Assert.True(compressed.Succeeded, compressed.Error);
        Assert.True(compressed.SavedBytes > 0, $"Nothing saved: {compressed.OnDiskBefore} -> {compressed.OnDiskAfter}");
        Assert.Equal(original, Hash(file));        // opens normally, same bytes

        var restored = WofCompressor.Decompress(dir);

        Assert.True(restored.Succeeded, restored.Error);
        Assert.True(restored.OnDiskAfter >= compressed.OnDiskAfter);
        Assert.Equal(original, Hash(file));
    }

    [Fact]
    public void A_missing_folder_is_an_error_not_a_crash()
    {
        using var s = new SandboxDirectory();

        var result = WofCompressor.Compress(Path.Combine(s.Root, "nope"));

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Compressing_a_folder_never_touches_what_a_junction_inside_points_at()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var s = new SandboxDirectory();
        var outside = s.CreateDirectory("outside");
        File.WriteAllText(Path.Combine(outside, "other.js"), Text(512));
        var cold = s.CreateDirectory("cold");
        File.WriteAllText(Path.Combine(cold, "own.js"), Text(512));
        Assert.True(LinkMaker.TryLink(Path.Combine(cold, "link"), outside), "Could not create the junction.");

        var sizer = new DevStorage.Core.Scanning.DirectorySizer(probeEveryFile: true);
        var outsideBefore = (await sizer.MeasureAsync(outside)).SizeBytes;

        var result = WofCompressor.Compress(cold);

        Assert.True(result.Succeeded, result.Error);
        Assert.True(result.SavedBytes > 0);
        Assert.Equal(outsideBefore, (await sizer.MeasureAsync(outside)).SizeBytes);

        WofCompressor.Decompress(cold);
    }

    [Fact]
    public void Compressing_does_not_change_access_or_write_times()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var s = new SandboxDirectory();
        var dir = s.CreateDirectory("tool");
        var file = Path.Combine(dir, "lib.js");
        File.WriteAllText(file, Text(512));
        var longAgo = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, longAgo);
        File.SetLastWriteTimeUtc(file, longAgo);

        WofCompressor.Compress(dir);

        Assert.Equal(longAgo, File.GetLastAccessTimeUtc(file));
        Assert.Equal(longAgo, File.GetLastWriteTimeUtc(file));

        WofCompressor.Decompress(dir);
        Assert.Equal(longAgo, File.GetLastAccessTimeUtc(file));
    }

    [Fact]
    public async Task A_hard_linked_file_is_left_alone_so_its_other_names_do_not_change()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var s = new SandboxDirectory();
        var store = s.CreateDirectory("store");
        var shared = Path.Combine(store, "shared.js");
        File.WriteAllText(shared, Text(512));
        var project = s.CreateDirectory("project");
        File.WriteAllText(Path.Combine(project, "own.js"), Text(512));

        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
               {
                   ArgumentList = { "/c", "mklink", "/H", Path.Combine(project, "linked.js"), shared },
                   UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
               })!)
        {
            p.WaitForExit(10_000);
        }
        Assert.True(File.Exists(Path.Combine(project, "linked.js")), "Could not create the hard link.");

        var sizer = new DevStorage.Core.Scanning.DirectorySizer(probeEveryFile: true);
        var storeBefore = (await sizer.MeasureAsync(store)).SizeBytes;

        var result = WofCompressor.Compress(project);

        Assert.True(result.SavedBytes > 0);                                   // own.js compressed
        Assert.Equal(storeBefore, (await sizer.MeasureAsync(store)).SizeBytes);  // the shared file was not

        WofCompressor.Decompress(project);
    }
}
