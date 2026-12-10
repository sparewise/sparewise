using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class DockerReclaimableTests
{
    [Fact]
    public void Docker_system_df_json_lines_are_parsed()
    {
        const string output =
            "{\"Active\":\"2\",\"Reclaimable\":\"1.2GB (50%)\",\"Size\":\"2.4GB\",\"TotalCount\":\"5\",\"Type\":\"Images\"}\n" +
            "{\"Active\":\"0\",\"Reclaimable\":\"512.5MB\",\"Size\":\"512.5MB\",\"TotalCount\":\"30\",\"Type\":\"Build Cache\"}\n" +
            "{\"Active\":\"1\",\"Reclaimable\":\"0B (0%)\",\"Size\":\"10kB\",\"TotalCount\":\"1\",\"Type\":\"Containers\"}\n";

        var usage = DockerReclaimable.Parse(output);

        Assert.Equal(3, usage.Count);
        Assert.Equal(1_200_000_000, usage[0].ReclaimableBytes);
        Assert.Equal(512_500_000, usage[1].SizeBytes);
        Assert.Equal("docker builder prune", usage[1].Command);
        Assert.Equal(0, usage[2].ReclaimableBytes);
        Assert.Equal(1_712_500_000, new DockerReport(true, usage, null).ReclaimableBytes);
    }

    [Fact]
    public void A_line_in_an_unexpected_shape_is_skipped()
    {
        var usage = DockerReclaimable.Parse("not json\n{\"Type\":\"Images\"}\n");
        Assert.Empty(usage);
    }

    [Theory]
    [InlineData("0B", 0)]
    [InlineData("10kB", 10_000)]
    [InlineData("1.5GB (30%)", 1_500_000_000)]
    [InlineData("", 0)]
    public void Sizes_use_Dockers_decimal_units(string text, long bytes)
    {
        Assert.Equal(bytes, DockerReclaimable.ParseSize(text));
    }
}
