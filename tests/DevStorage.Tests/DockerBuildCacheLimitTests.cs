using DevStorage.Core.Budgets;

namespace DevStorage.Tests;

/// <summary>Docker's build cache limit, read from sandbox settings files only.</summary>
public class DockerBuildCacheLimitTests
{
    private static DockerBuildCacheStatus ReadJson(SandboxDirectory s, string json)
    {
        var path = s.CreateFile("daemon.json", 0);
        File.WriteAllText(path, json);
        return DockerBuildCacheLimit.Read(path);
    }

    [Fact]
    public void No_settings_file_means_dockers_default_and_says_where_to_change_it()
    {
        using var s = new SandboxDirectory();

        var status = DockerBuildCacheLimit.Read(Path.Combine(s.Root, "daemon.json"));

        Assert.False(status.ConfigFound);
        Assert.Contains("Settings > Docker Engine", status.Advice);
    }

    [Fact]
    public void The_older_key_is_shown_as_written()
    {
        using var s = new SandboxDirectory();

        var status = ReadJson(s, """{"builder":{"gc":{"enabled":true,"defaultKeepStorage":"20GB"}}}""");

        Assert.True(status.GcEnabled);
        Assert.Equal("defaultKeepStorage = 20GB", status.Limit);
    }

    [Fact]
    public void The_newer_key_is_shown_too()
    {
        using var s = new SandboxDirectory();

        var status = ReadJson(s, """{"builder":{"gc":{"defaultReservedSpace":"10GB"}}}""");

        Assert.Equal("defaultReservedSpace = 10GB", status.Limit);
    }

    [Fact]
    public void People_read_the_size_not_the_setting_name()
    {
        using var s = new SandboxDirectory();

        var keep = ReadJson(s, """{"builder":{"gc":{"defaultKeepStorage":"20GB"}}}""");
        Assert.StartsWith("Docker keeps the build cache within 20 GB.", keep.Advice);
        Assert.DoesNotContain("defaultKeepStorage", keep.Advice);

        // A reserved space is a floor, not a ceiling, and is said as one.
        var reserved = ReadJson(s, """{"builder":{"gc":{"defaultReservedSpace":"10GB"}}}""");
        Assert.StartsWith("Docker always lets the build cache keep at least 10 GB before cleaning it.", reserved.Advice);
    }

    [Fact]
    public void Cleanup_turned_off_is_called_out()
    {
        using var s = new SandboxDirectory();

        var status = ReadJson(s, """{"builder":{"gc":{"enabled":false}}}""");

        Assert.False(status.GcEnabled);
        Assert.Contains("only grows", status.Advice);
    }

    [Fact]
    public void Other_settings_without_a_builder_section_mean_the_default()
    {
        using var s = new SandboxDirectory();

        var status = ReadJson(s, """{"experimental": false, "features": {"buildkit": true}}""");

        Assert.True(status.ConfigFound);
        Assert.Null(status.Limit);
        Assert.Contains("default applies", status.Advice);
    }

    [Fact]
    public void A_broken_file_is_reported_not_thrown_and_never_changed()
    {
        using var s = new SandboxDirectory();
        const string broken = "{ \"builder\": ";

        var status = ReadJson(s, broken);

        Assert.Contains("could not be read", status.Advice);
        Assert.Equal(broken, File.ReadAllText(Path.Combine(s.Root, "daemon.json")));
    }
}
