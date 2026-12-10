using DevStorage.App.ViewModels;

namespace DevStorage.Tests;

public sealed class OldVersionNoticeTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(false, true, 60, true)]   // updates off, 60 days old: mention it
    [InlineData(false, true, 59, false)]  // not old enough yet
    [InlineData(true, true, 400, false)]  // automatic updates on: they keep it current
    [InlineData(false, false, 400, false)] // a copy that cannot update itself (Store, zip, test build)
    public void Notice_only_when_updates_are_off_and_the_copy_is_old(bool auto, bool possible, int daysOld, bool expected) =>
        Assert.Equal(expected, MainViewModel.IsOldVersion(auto, possible, Now.AddDays(-daysOld), Now));

    [Fact]
    public void Unknown_build_date_never_shows_the_notice() =>
        Assert.False(MainViewModel.IsOldVersion(false, true, null, Now));
}
