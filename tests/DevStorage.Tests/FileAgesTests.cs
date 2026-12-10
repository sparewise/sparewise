using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>File ages: five spans by the last-changed date, adding up every byte once.</summary>
public sealed class FileAgesTests
{
    private static readonly DateTime Now = new(2026, 10, 14, 12, 0, 0, DateTimeKind.Utc);

    private static FileFacts File(long bytes, int daysAgo) => new($@"C:\x\{bytes}.bin", bytes, Now.AddDays(-daysAgo), Now);

    [Theory]
    [InlineData(0, FileAge.UnderMonth)]
    [InlineData(29, FileAge.UnderMonth)]
    [InlineData(30, FileAge.UnderSixMonths)]
    [InlineData(200, FileAge.UnderYear)]
    [InlineData(400, FileAge.UnderThreeYears)]
    [InlineData(2000, FileAge.OverThreeYears)]
    public void Each_date_falls_in_one_span(int daysAgo, FileAge expected) =>
        Assert.Equal(expected, FileAges.Of(Now.AddDays(-daysAgo), Now));

    [Fact]
    public void Spans_add_up_to_the_folder_newest_first()
    {
        var b = FileAges.Summarise(@"C:\x", [File(10, 1), File(20, 2), File(300, 1500), File(5, 100)], Now);
        Assert.Equal(335, b.TotalBytes);
        Assert.Equal(4, b.TotalCount);
        Assert.Equal(FileAge.UnderMonth, b.Ages[0].Age);
        Assert.Equal(30, b.Ages[0].Bytes);
        Assert.Equal(300, b.Ages.Single(a => a.Age == FileAge.OverThreeYears).Bytes);
        Assert.Equal(0, b.Ages.Single(a => a.Age == FileAge.UnderYear).Count);
    }
}
