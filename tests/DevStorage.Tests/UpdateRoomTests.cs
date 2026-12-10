using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Windows Update history lines laid out as Windows reports them.</summary>
public sealed class UpdateRoomTests
{
    private static readonly DateTime Now = new(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc);
    private const int DiskFull = unchecked((int)0x80070070), Other = unchecked((int)0x80240017);
    private const long GB = 1024L * 1024 * 1024;
    private const string Monthly = "2026-10 Cumulative Update for Windows 11 Version 26H2 for x64-based Systems (KB5060000)";
    private const string Feature = "Feature update to Windows 11, version 26H2";

    [Fact]
    public void A_monthly_update_that_failed_for_space_needs_10_GB_free()
    {
        var need = UpdateRoom.Check([new(Now.AddDays(-2), Monthly, 4, DiskFull)], freeBytes: 3 * GB, Now);

        Assert.NotNull(need);
        Assert.Equal(10 * GB, need.NeededFreeBytes);
        Assert.Equal(7 * GB, need.ShortfallBytes);
    }

    [Fact]
    public void A_feature_update_needs_20_GB()
    {
        var need = UpdateRoom.Check([new(Now.AddDays(-1), Feature, 4, DiskFull)], 5 * GB, Now);
        Assert.Equal(15 * GB, need!.ShortfallBytes);
    }

    [Fact]
    public void Nothing_is_reported_for_other_errors_old_failures_or_an_update_installed_since()
    {
        Assert.Null(UpdateRoom.Check([new(Now.AddDays(-1), Monthly, 4, Other)], 1 * GB, Now));
        Assert.Null(UpdateRoom.Check([new(Now.AddDays(-45), Monthly, 4, DiskFull)], 1 * GB, Now));
        Assert.Null(UpdateRoom.Check(
            [new(Now.AddDays(-3), Monthly, 4, DiskFull), new(Now.AddDays(-1), Monthly, 2, 0)], 1 * GB, Now));
    }

    private const string EventsXml =
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>20</EventID>" +
        "<TimeCreated SystemTime='2026-10-05T03:00:00.000Z'/></System><EventData>" +
        "<Data Name='errorCode'>0x80070070</Data><Data Name='updateTitle'>2026-10 Cumulative Update (KB5060000)</Data></EventData></Event>" +
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>19</EventID>" +
        "<TimeCreated SystemTime='2026-10-01T03:00:00.000Z'/></System><EventData>" +
        "<Data Name='updateTitle'>Security Intelligence Update</Data></EventData></Event>" +
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>41</EventID>" +
        "<TimeCreated SystemTime='2026-10-01T03:00:00.000Z'/></System><EventData><Data Name='updateTitle'>x</Data></EventData></Event>";

    [Fact]
    public void Windows_update_events_are_read_with_their_title_and_disk_full_code()
    {
        var entries = UpdateRoom.ParseEvents(EventsXml);

        Assert.Equal(2, entries.Count);                                   // event 41 (downloaded) is not an install
        Assert.Equal(DiskFull, entries[0].HResult);
        Assert.Equal(4, entries[0].ResultCode);
        Assert.Equal("2026-10 Cumulative Update (KB5060000)", entries[0].Title);
        Assert.Equal(new DateTime(2026, 10, 5, 3, 0, 0, DateTimeKind.Utc), entries[0].Utc);
        Assert.Equal(2, entries[1].ResultCode);
        Assert.Empty(UpdateRoom.ParseEvents("not xml <"));
        Assert.NotNull(UpdateRoom.Check(entries, 1 * GB, Now));            // read and judged end to end
    }

    [Fact]
    public void Reading_this_pcs_own_log_never_throws()
    {
        var entries = UpdateRoom.ReadHistory();
        Assert.All(entries, e => Assert.Contains(e.ResultCode, new[] { 2, 4 }));
    }

    [Fact]
    public void Enough_room_now_is_a_shortfall_of_zero_so_retrying_is_the_advice()
    {
        var need = UpdateRoom.Check([new(Now.AddDays(-1), Monthly, 4, DiskFull)], 50 * GB, Now);
        Assert.Equal(0, need!.ShortfallBytes);
    }
}
