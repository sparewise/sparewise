using System.Text;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class RecycleBinContentsTests : IDisposable
{
    private readonly string _bin = Directory.CreateTempSubdirectory("bin-").FullName;
    public void Dispose() { try { Directory.Delete(_bin, true); } catch (IOException) { } }

    private static byte[] Version2(string path, long bytes, DateTime deletedUtc)
    {
        var data = new List<byte>();
        data.AddRange(BitConverter.GetBytes(2L));
        data.AddRange(BitConverter.GetBytes(bytes));
        data.AddRange(BitConverter.GetBytes(deletedUtc.ToFileTimeUtc()));
        data.AddRange(BitConverter.GetBytes(path.Length + 1));
        data.AddRange(Encoding.Unicode.GetBytes(path + "\0"));
        return data.ToArray();
    }

    [Fact]
    public void Reads_a_Windows_10_index_file()
    {
        var when = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        var item = RecycleBinContents.Parse(Version2(@"C:\Users\me\Videos\holiday.mp4", 2_100_000_000, when));
        Assert.NotNull(item);
        Assert.Equal(@"C:\Users\me\Videos\holiday.mp4", item!.OriginalPath);
        Assert.Equal(2_100_000_000, item.Bytes);
        Assert.Equal(when, item.DeletedUtc);
    }

    [Fact]
    public void Lists_the_biggest_first_and_ignores_anything_that_is_not_an_index()
    {
        var now = DateTime.UtcNow;
        File.WriteAllBytes(Path.Combine(_bin, "$IAAA.mp4"), Version2(@"C:\a.mp4", 500, now));
        File.WriteAllBytes(Path.Combine(_bin, "$IBBB.zip"), Version2(@"C:\b.zip", 9000, now));
        File.WriteAllBytes(Path.Combine(_bin, "$ICCC.txt"), Version2(@"C:\c.txt", 10, now));
        File.WriteAllBytes(Path.Combine(_bin, "$RBBB.zip"), new byte[64]);       // the deleted file itself: never read
        File.WriteAllBytes(Path.Combine(_bin, "$IBAD"), [1, 2, 3]);             // damaged index: skipped

        var biggest = RecycleBinContents.Biggest(2, [_bin]);

        Assert.Equal([@"C:\b.zip", @"C:\a.mp4"], biggest.Select(i => i.OriginalPath));
    }

    [Fact]
    public void An_unknown_version_is_not_read() =>
        Assert.Null(RecycleBinContents.Parse(new byte[] { 9, 0, 0, 0, 0, 0, 0, 0 }.Concat(new byte[40]).ToArray()));
}
