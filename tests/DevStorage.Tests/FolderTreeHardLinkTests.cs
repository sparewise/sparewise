using System.Runtime.InteropServices;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>The walked drive map counts a large file with two names (a hard link) once, like the scan does.</summary>
public sealed class FolderTreeHardLinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "links-" + Guid.NewGuid().ToString("N"));

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newName, string existing, IntPtr reserved);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void A_large_hard_linked_file_counts_once_and_small_files_as_before()
    {
        var a = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        var big = Path.Combine(a, "model.bin");
        using (var f = File.Create(big)) f.SetLength(DirectorySizer.ProbeThresholdBytes);
        Assert.True(CreateHardLink(Path.Combine(b, "model.bin"), big, IntPtr.Zero), "hard links need NTFS");
        File.WriteAllText(Path.Combine(b, "small.txt"), "12345");

        var tree = FolderTreeBuilder.Build(_root);

        Assert.Equal(DirectorySizer.ProbeThresholdBytes + 5, tree.Root.Bytes);
    }
}
