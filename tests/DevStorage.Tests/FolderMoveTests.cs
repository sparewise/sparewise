using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class FolderMoveTests
{
    private const long Gb = 1L << 30;

    [Fact]
    public void Big_folders_on_the_system_drive_get_an_internal_drive_that_fits_first()
    {
        var suggestions = FolderMove.Suggest(
        [
            ("Pictures", @"C:\Users\u\Pictures", 40 * Gb),
            ("Videos", @"C:\Users\u\Videos", 200 * Gb),        // fits nowhere with room to spare
            ("Music", @"C:\Users\u\Music", Gb / 2),           // too small to bother
            ("Documents", @"C:\Users\u\OneDrive\Documents", 30 * Gb),   // OneDrive: moving breaks syncing
            ("Downloads", @"E:\Downloads", 50 * Gb)           // already elsewhere
        ], @"C:\", [new(@"C:\", 10 * Gb, false), new(@"E:\", 60 * Gb, false), new(@"F:\", 120 * Gb, true)]);

        var only = Assert.Single(suggestions);
        Assert.Equal("Pictures", only.Name);
        Assert.Equal(@"E:\", only.Target.Root);   // an internal disk before a card or USB drive with more room
        Assert.False(only.Target.Removable);
    }

    [Fact]
    public void A_FAT32_drive_is_never_suggested_because_big_files_would_stop_the_move()
    {
        Assert.Empty(FolderMove.Suggest([("Videos", @"C:\Users\u\Videos", 20 * Gb)], @"C:\",
            [new(@"C:\", 10 * Gb, false), new(@"F:\", 100 * Gb, true, "FAT32")]));
        var exfat = Assert.Single(FolderMove.Suggest([("Videos", @"C:\Users\u\Videos", 20 * Gb)], @"C:\",
            [new(@"C:\", 10 * Gb, false), new(@"F:\", 100 * Gb, true, "exFAT")]));
        Assert.Equal(@"F:\", exfat.Target.Root);
    }

    [Fact]
    public void With_only_the_system_drive_nothing_is_suggested()
    {
        Assert.Empty(FolderMove.Suggest([("Pictures", @"C:\Users\u\Pictures", 40 * Gb)], @"C:\", [new(@"C:\", 400 * Gb, false)]));
    }
}
