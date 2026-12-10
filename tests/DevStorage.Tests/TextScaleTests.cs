using DevStorage.App;

namespace DevStorage.Tests;

public sealed class TextScaleTests
{
    [Theory]
    [InlineData("150", 150)]
    [InlineData("100", 100)]
    [InlineData("50", 100)]     // below Windows' range: never shrink
    [InlineData("400", 225)]    // above it: Windows' own maximum
    [InlineData("big", null)]
    [InlineData(null, null)]
    public void Text_size_values_are_kept_within_Windows_range(string? text, int? expected)
    {
        Assert.Equal(expected, TextScale.Parse(text));
    }
}
