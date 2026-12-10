using DevStorage.App.ViewModels;

namespace DevStorage.Tests;

public sealed class ReportSummaryTests
{
    [Fact]
    public void A_report_with_no_rows_shows_the_first_sentence_of_its_note()
    {
        var docker = new ReportSectionViewModel("Docker", "Docker is not running. Start Docker Desktop to see what is reclaimable.", []);
        Assert.Equal("Docker is not running.", docker.Summary);
    }

    [Fact]
    public void A_report_with_no_rows_and_no_note_never_shows_a_blank_line() =>
        Assert.Equal("Nothing found", new ReportSectionViewModel("Docker", "", []).Summary);
}

public sealed class SearchResultPathTests
{
    [Theory]
    [InlineData(@"C:\Users\you", @"C:\Users\you\Videos\clips\a.mp4", @".\Videos\clips")]
    [InlineData(@"C:\Users\you\", @"C:\Users\you\b.iso", ".")]
    [InlineData(@"C:\Users\you", @"D:\Other\c.zip", @"D:\Other")]
    public void Results_show_the_folder_below_the_searched_one(string searched, string file, string expected) =>
        Assert.Equal(expected, DevStorage.App.ViewModels.MainViewModel.WhereBelow(searched, file));
}
