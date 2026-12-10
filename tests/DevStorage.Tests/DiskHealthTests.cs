using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class DiskHealthTests
{
    [Theory]
    [InlineData(0, DiskHealthState.Healthy)]
    [InlineData(1, DiskHealthState.Warning)]
    [InlineData(2, DiskHealthState.Unhealthy)]
    [InlineData(5, DiskHealthState.Unknown)]
    [InlineData(42, DiskHealthState.Unknown)]
    public void Windows_health_codes_are_read_as_documented_and_others_are_unknown(int code, DiskHealthState expected)
    {
        Assert.Equal(expected, DiskHealth.Health(code));
    }

    [Theory]
    [InlineData(4, 17, "NVMe SSD")]
    [InlineData(4, 11, "SATA SSD")]
    [InlineData(3, 11, "SATA HDD")]
    [InlineData(3, 7, "USB HDD")]
    [InlineData(0, 7, "USB")]
    [InlineData(4, 0, "SSD")]
    [InlineData(0, 0, "")]
    public void Disk_kind_is_named_from_media_and_bus(int media, int bus, string expected)
    {
        Assert.Equal(expected, DiskHealth.Kind(media, bus));
    }
}
