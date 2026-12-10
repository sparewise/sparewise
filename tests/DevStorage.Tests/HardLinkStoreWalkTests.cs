using System.Runtime.InteropServices;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// uv's cache and pnpm's store are measured from folder listings (each entry's file ID, no file opened): 45 s became
/// seconds for uv's 166,000 files. The figures must be the same as counting each file once by identity.
/// </summary>
public sealed class HardLinkStoreWalkTests
{
    [Fact]
    public async Task A_hard_link_store_counts_every_name_but_each_file_once()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var s = new SandboxDirectory();
        var store = Path.Combine(s.Root, "uv", "cache");
        long unique = 0;
        var originals = new List<string>();
        for (var d = 0; d < 6; d++)
        {
            var dir = Path.Combine(store, "archive-v0", $"pkg{d}", "lib", "site");
            Directory.CreateDirectory(dir);
            for (var f = 0; f < 20; f++)
            {
                var file = Path.Combine(dir, $"m{f}.py");
                var bytes = 1000 + d * 100 + f;
                File.WriteAllBytes(file, new byte[bytes]);
                unique += bytes;
                originals.Add(file);
            }
        }
        // Each installed environment links to the same files: 40 extra names, no extra bytes.
        var links = Path.Combine(store, "builds-v0", "env");
        Directory.CreateDirectory(links);
        var linked = 0;
        foreach (var original in originals.Take(40))
            if (CreateHardLinkW(Path.Combine(links, $"l{linked}.py"), original, IntPtr.Zero)) linked++;
        if (linked == 0) return;   // the file system cannot hard-link here

        Assert.True(DirectorySizer.IsHardLinkStore(store));
        var size = await new DirectorySizer().MeasureAsync(store);

        Assert.Equal(originals.Count + linked, size.FileCount);
        Assert.Equal(unique, size.SizeBytes);
        Assert.Equal(linked, size.DeduplicatedLinks);
        Assert.NotNull(size.LastWriteUtc);
    }

    [Fact]
    public async Task A_file_compressed_in_place_inside_a_store_counts_at_its_real_size()
    {
        // Windows lists a file compressed in place (Shrink, compact /exe) at its full length; only asking the file
        // gives its real size. Inside a hard-link store those are asked one by one.
        if (!OperatingSystem.IsWindows()) return;
        using var s = new SandboxDirectory();
        var store = Path.Combine(s.Root, "uv", "cache", "archive-v0");
        Directory.CreateDirectory(store);
        var file = Path.Combine(store, "big.txt");
        File.WriteAllText(file, string.Concat(Enumerable.Repeat("compressible text ", 200_000)));
        var full = new FileInfo(file).Length;

        var shrink = DevStorage.Core.Compression.WofCompressor.Compress(store);
        if (!shrink.Succeeded || shrink.SavedBytes == 0) return;   // in-place compression not available here

        var size = await new DirectorySizer().MeasureAsync(Path.Combine(s.Root, "uv", "cache"));
        Assert.True(size.SizeBytes < full / 2, $"counted {size.SizeBytes} of {full}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
}
