using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>iCloud folders: only what is downloaded counts, missing or empty folders are left out.</summary>
public sealed class ICloudSpaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "icloud-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void Downloaded_folders_are_measured_largest_first()
    {
        var drive = Directory.CreateDirectory(Path.Combine(_root, "iCloudDrive")).FullName;
        var photos = Directory.CreateDirectory(Path.Combine(_root, "Pictures", "iCloud Photos", "Photos")).FullName;
        File.WriteAllText(Path.Combine(drive, "notes.txt"), "abc");
        File.WriteAllText(Path.Combine(photos, "IMG_0001.HEIC"), "1234567890");
        Directory.CreateDirectory(Path.Combine(_root, "iCloudPhotos"));   // empty: left out

        var found = ICloudSpace.Measure([
            ("iCloud Drive", drive),
            ("iCloud Photos", Path.Combine(_root, "Pictures", "iCloud Photos")),
            ("iCloud Photos", Path.Combine(_root, "iCloudPhotos")),
            ("iCloud Drive", Path.Combine(_root, "missing"))]);

        Assert.Equal([("iCloud Photos", 10L), ("iCloud Drive", 3L)], found.Select(f => (f.Name, f.LocalBytes)));
    }
}
