using DevStorage.App.ViewModels;

namespace DevStorage.Tests;

/// <summary>
/// Drive map, Show in File Explorer (owner report 2026-10-16): the drive root was passed as "C:\", where the
/// backslash escapes the closing quote, so Explorer opened Documents instead of the drive.
/// </summary>
public class ExplorerArgumentTests
{
    [Theory]
    [InlineData(@"C:\", false, @"C:\")]
    [InlineData(@"D:", false, @"D:\")]
    [InlineData(@"C:\", true, @"C:\")]
    [InlineData(@"C:\Program Files\", false, "\"C:\\Program Files\"")]
    [InlineData(@"C:\Users\me\big file.iso", true, "/select,\"C:\\Users\\me\\big file.iso\"")]
    [InlineData(@"C:\Users\me\folder\", true, "/select,\"C:\\Users\\me\\folder\"")]
    public void NeverEndsAQuotedPathWithABackslash(string path, bool select, string expected)
    {
        var argument = MainViewModel.ExplorerArgument(path, select);
        Assert.Equal(expected, argument);
        Assert.DoesNotContain("\\\"", argument);
    }
}
