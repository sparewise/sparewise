using DevStorage.App;

namespace DevStorage.Tests;

public sealed class UpdatesTests
{
    [Fact]
    public void Builds_point_updates_at_the_public_repository()
    {
        Assert.True(AppUpdates.Enabled);
        Assert.Equal("https://github.com/sparewise/sparewise", AppUpdates.RepositoryUrl);
    }

    [Fact]
    public void An_organization_policy_of_updates_off_stops_every_check_and_download()
    {
        Assert.True(AppUpdates.Configured);
        Assert.True(AppUpdates.IsEnabled(DevStorage.Core.Engine.ManagedPolicy.None));
        Assert.True(AppUpdates.IsEnabled(new DevStorage.Core.Engine.ManagedPolicy { AutomaticUpdates = DevStorage.Core.Engine.UpdatePolicy.On }));
        Assert.True(AppUpdates.IsEnabled(new DevStorage.Core.Engine.ManagedPolicy { AutomaticUpdates = DevStorage.Core.Engine.UpdatePolicy.PauseAllowed }));
        Assert.False(AppUpdates.IsEnabled(new DevStorage.Core.Engine.ManagedPolicy { AutomaticUpdates = DevStorage.Core.Engine.UpdatePolicy.Off }));
        // A broken policy fails closed here too.
        Assert.False(AppUpdates.IsEnabled(new DevStorage.Core.Engine.ManagedPolicy { Problem = "bad value" }));
    }

    [Fact]
    public void The_issue_link_carries_only_the_versions()
    {
        var url = AppUpdates.IssueUrl("1.2.3", "Microsoft Windows NT 10.0.26200.0")!;

        Assert.StartsWith("https://github.com/sparewise/sparewise/issues/new?", url);
        Assert.Contains("1.2.3", Uri.UnescapeDataString(url));
        Assert.DoesNotContain(Environment.UserName, Uri.UnescapeDataString(url), StringComparison.OrdinalIgnoreCase);
    }
}
