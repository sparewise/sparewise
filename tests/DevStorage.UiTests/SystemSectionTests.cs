namespace DevStorage.UiTests;

/// <summary>The Windows extras section opens from the navigation. Check is not pressed here.</summary>
[Collection("App")]
public sealed class SystemSectionTests(AppFixture app)
{
    [Fact]
    public void The_windows_extras_section_opens_with_its_check_button()
    {
        app.ShowSection("NavSystem");

        Assert.NotNull(app.Find("CheckSystemButton", TimeSpan.FromSeconds(5)));
        // Opening the section starts the check, so wait past "Checking Windows items...".
        var status = app.Find("SystemStatusText")!;
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!status.Name.Contains("changed", StringComparison.Ordinal) && DateTime.UtcNow < until) Thread.Sleep(200);
        Assert.Contains("changed", status.Name, StringComparison.Ordinal);   // "is" before checking, "was" after

        app.ShowSection("NavOverview");
    }
}
