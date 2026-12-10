using DevStorage.App.ViewModels;

namespace DevStorage.Tests;

public sealed class DriveTileShareTests
{
    private static DriveTileViewModel Tile(double share) => new()
    {
        Folder = null, Name = "Users", Size = "299.9 GB", X = 0, Y = 0, Width = 100, Height = 50, Colour = "#FF000000", Share = share
    };

    [Fact]
    public void The_tooltip_says_what_part_of_the_folder_a_tile_is()
    {
        Assert.Contains("60", Tile(0.6).ToolTip);
        Assert.Contains("%", Tile(0.6).ToolTip);
    }

    [Fact]
    public void A_sliver_reads_as_less_than_one_percent() => Assert.Contains("<1%", Tile(0.004).ToolTip);
}
