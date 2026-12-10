using DevStorage.Core;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class TimeAgoTests
{
    [Fact]
    public void One_is_singular_and_more_are_plural()
    {
        Assert.Equal("1 year", TimeAgo.Count(1, "year"));
        Assert.Equal("3 months", TimeAgo.Count(3, "month"));
    }

    [Fact]
    public void Usage_labels_read_correctly()
    {
        var now = new DateTime(2026, 9, 27, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal("modified 1 year ago",
            LastAccessTracking.DescribeUsage(null, now.AddDays(-400), LastAccessAvailability.Disabled, now));
        Assert.Equal("modified 1 month ago",
            LastAccessTracking.DescribeUsage(null, now.AddDays(-40), LastAccessAvailability.Disabled, now));
    }
}
