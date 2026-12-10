using DevStorage.App;

namespace DevStorage.Tests;

public sealed class CountUpTests
{
    [Theory]
    [InlineData("434.1 GB", 0.0, "0.0 GB")]
    [InlineData("434.1 GB", 1.0, "434.1 GB")]
    [InlineData("202,0 Go", 1.0, "202,0 Go")]   // a decimal comma stays a comma
    [InlineData("12 apps", 1.0, "12 apps")]
    public void Each_frame_keeps_the_unit_and_ends_on_the_exact_value(string target, double progress, string expected)
    {
        Assert.Equal(expected, CountUp.Frame(target, progress));
    }

    [Fact]
    public void Halfway_is_most_of_the_way_there_and_never_overshoots()
    {
        var half = double.Parse(CountUp.Frame("100.0 GB", 0.5).Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);

        Assert.InRange(half, 80, 100);
        Assert.Equal("100.0 GB", CountUp.Frame("100.0 GB", 1.5));
    }

    [Fact]
    public void Text_without_a_leading_number_is_shown_as_it_is()
    {
        Assert.Equal("—", CountUp.Frame("—", 0.3));
    }
}
