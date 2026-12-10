namespace DevStorage.UiTests;

/// <summary>The Installed apps section opens from the navigation. Nothing is listed or removed here.</summary>
[Collection("App")]
public sealed class AppsSectionTests(AppFixture app)
{
    [Fact]
    public void The_installed_apps_section_opens_with_its_buttons()
    {
        app.ShowSection("NavApps");
        // The status line belongs to All apps; another test sharing the window may have left another tab open.
        app.Find("AllAppsTab", TimeSpan.FromSeconds(5))?.Patterns.SelectionItem.PatternOrDefault?.Select();

        Assert.NotNull(app.Find("ListAppsButton", TimeSpan.FromSeconds(5)));
        Assert.NotNull(app.Find("OpenAppsSettingsButton", TimeSpan.FromSeconds(5)));
        // The section lists apps as it opens; "is" changed before that, "was" after. Wait out the listing.
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("AppsStatusText", TimeSpan.FromSeconds(1))?.Name.Contains("changed", StringComparison.Ordinal) == true,
            TimeSpan.FromSeconds(60)), $"Unexpected status: {app.Find("AppsStatusText")?.Name}");

        app.ShowSection("NavOverview");
    }
}
