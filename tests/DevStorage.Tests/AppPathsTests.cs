using DevStorage.Core;

namespace DevStorage.Tests;

public sealed class AppPathsTests
{
    [UnixFact]
    public void The_tool_keeps_its_files_in_the_home_folder_it_scans()
    {
        // .NET's own data folder on macOS ignores HOME, which once put scan
        // history in a different home from the one scanned.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

        var root = OperatingSystem.IsLinux() && !string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg) ? xdg : home;

        Assert.StartsWith(root.TrimEnd('/') + "/", AppPaths.DataDirectory);
        Assert.EndsWith("DevStorage", AppPaths.DataDirectory);
    }

    [WindowsFact]
    public void Windows_keeps_the_existing_local_app_data_folder()
    {
        // The test run redirects the data folder (TestDataFolder), so the platform default is checked directly.
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevStorage"),
            AppPaths.PlatformDefault);
    }
}
