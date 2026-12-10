using System.Buffers.Binary;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class NvmeHealthTests
{
    private static byte[] Page(int kelvin = 328, byte spare = 100, byte threshold = 10, byte used = 4, ulong errors = 0, byte warning = 0)
    {
        var p = new byte[512];
        p[0] = warning;
        BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(1), (ushort)kelvin);
        p[3] = spare; p[4] = threshold; p[5] = used;
        BinaryPrimitives.WriteUInt64LittleEndian(p.AsSpan(128), 1776);   // power-on hours
        BinaryPrimitives.WriteUInt64LittleEndian(p.AsSpan(144), 8);      // unsafe shutdowns
        BinaryPrimitives.WriteUInt64LittleEndian(p.AsSpan(160), errors);
        return p;
    }

    [Fact]
    public void Reads_the_health_page_as_the_NVMe_specification_lays_it_out()
    {
        var log = NvmeHealthLog.Parse(Page())!;
        Assert.Equal((55, 100, 10, 4, 0UL, 1776UL, 8UL), (log.TemperatureC, log.AvailableSparePercent, log.SpareThresholdPercent,
            log.PercentageUsed, log.MediaErrors, log.PowerOnHours, log.UnsafeShutdowns));
        Assert.False(log.NeedsAttention);
    }

    [Theory]
    [InlineData(1, 100, 10, 4, 0)]    // the drive raised a warning itself
    [InlineData(0, 5, 10, 4, 0)]      // spare blocks below its own threshold
    [InlineData(0, 100, 10, 92, 0)]   // 90 % or more of its rated life used
    [InlineData(0, 100, 10, 4, 3)]    // data it could not recover
    public void Wear_or_errors_ask_for_a_backup(byte warning, byte spare, byte threshold, byte used, ulong errors) =>
        Assert.True(NvmeHealthLog.Parse(Page(spare: spare, threshold: threshold, used: used, errors: errors, warning: warning))!.NeedsAttention);

    [Fact]
    public void A_page_with_no_answer_is_not_read_as_a_healthy_drive()
    {
        Assert.Null(NvmeHealthLog.Parse(new byte[512]));
        Assert.Null(NvmeHealthLog.Parse(new byte[10]));
    }
}
