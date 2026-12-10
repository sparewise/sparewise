using DevStorage.App.ViewModels;

namespace DevStorage.Tests;

public sealed class ShareTests
{
    [Theory]
    [InlineData("email", "mailto:?subject=")]
    [InlineData("whatsapp", "https://wa.me/?text=")]
    [InlineData("x", "https://x.com/intent/post?text=")]
    [InlineData("linkedin", "https://www.linkedin.com/sharing/share-offsite/?url=")]
    [InlineData("reddit", "https://www.reddit.com/submit?url=")]
    [InlineData("facebook", "https://www.facebook.com/sharer/sharer.php?u=")]
    public void Each_service_gets_its_own_share_page_with_the_link_encoded(string target, string start)
    {
        var link = MainViewModel.ShareLink(target, "I freed 5 GB & more", MainViewModel.ShareUrl)!;
        Assert.StartsWith(start, link);
        Assert.Contains(Uri.EscapeDataString(MainViewModel.ShareUrl), link);
        Assert.DoesNotContain("&more", link);
    }

    [Fact]
    public void An_unknown_service_opens_nothing() => Assert.Null(MainViewModel.ShareLink("somewhere", "m", MainViewModel.ShareUrl));
}
