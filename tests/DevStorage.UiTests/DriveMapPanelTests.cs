namespace DevStorage.UiTests;

/// <summary>
/// The drive map section is reachable from the navigation and has its controls.
/// Map is never pressed here: that would list the real drive.
/// </summary>
[Collection("App")]
public sealed class DriveMapPanelTests(AppFixture app)
{
    [Fact]
    public void The_drive_map_section_opens_with_a_drive_to_choose_and_a_map_button()
    {
        app.ShowSection("NavDriveMap");

        Assert.NotNull(app.Find("MapDriveCombo", TimeSpan.FromSeconds(5)));
        var map = app.Find("MapDriveButton", TimeSpan.FromSeconds(5));
        Assert.NotNull(map);
        Assert.True(map!.IsEnabled, "A drive should be chosen already, so Map is ready.");
        Assert.Contains("nothing is changed", app.Find("DriveMapStatusText")!.Name, StringComparison.OrdinalIgnoreCase);

        app.ShowSection("NavOverview");
    }
}
