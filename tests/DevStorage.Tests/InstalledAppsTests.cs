using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class InstalledAppsTests
{
    private static UninstallEntry Entry(string? name, int? kb = 1000, string? uninstall = "\"C:\\x\\unins000.exe\"",
        bool system = false, string? parent = null, string? release = null, string? version = "1.0", string? location = null,
        string? date = null) =>
        new(name, "Pub", version, kb, date, location, uninstall, null, system, parent, release, false);

    [Fact]
    public void Only_what_Windows_lists_as_an_installed_app_is_kept()
    {
        var apps = InstalledApps.FromEntries(
        [
            Entry("Game", kb: 5_000_000),
            Entry(null),
            Entry("  "),
            Entry("Hidden runtime", system: true),
            Entry("Office update", parent: "Office"),
            Entry("KB500", release: "Security Update"),
            Entry("No uninstaller", uninstall: null),
            Entry("Editor", kb: 200_000)
        ], measureFolders: false);

        Assert.Equal(["Game", "Editor"], apps.Select(a => a.Name));
        Assert.Equal(5_000_000L * 1024, apps[0].SizeBytes);
        Assert.False(apps[0].SizeMeasured);
    }

    [Fact]
    public void The_same_app_registered_in_both_32_and_64_bit_keys_appears_once()
    {
        var apps = InstalledApps.FromEntries([Entry("Tool", kb: 10), Entry("Tool", kb: 20)], measureFolders: false);

        Assert.Single(apps);
        Assert.Equal(20 * 1024, apps[0].SizeBytes);
    }

    [Fact]
    public void The_install_folder_is_measured_when_Windows_records_one()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("app/app.exe", 3000);
        s.CreateFile("app/data/big.pak", 7000);
        var exe = Path.Combine(s.Root, "app", "app.exe");
        var used = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(exe, used);

        var app = InstalledApps.FromEntries([Entry("App", kb: 1, location: Path.Combine(s.Root, "app"))], measureFolders: true).Single();

        Assert.Equal(10_000, app.SizeBytes);
        Assert.True(app.SizeMeasured);
        Assert.Equal(used, app.LastUsedUtc);
        Assert.Equal(used, File.GetLastAccessTimeUtc(exe));   // reading it changed nothing
    }

    [Fact]
    public void A_folder_shared_by_two_apps_is_counted_once()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("suite/core.dll", 8000);
        var folder = Path.Combine(s.Root, "suite");

        var apps = InstalledApps.FromEntries(
            [Entry("Suite Writer", kb: 2, location: folder), Entry("Suite Sheets", kb: 3, location: folder)],
            measureFolders: true);

        Assert.Equal(2, apps.Count);
        Assert.Single(apps, a => a.SizeMeasured);
        Assert.Equal(8000 + 3 * 1024, apps.Sum(a => a.SizeBytes));   // folder once (Writer), Sheets as declared
    }

    [Fact]
    public void A_folder_holding_another_apps_folder_is_not_measured_as_a_whole()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("tools/main.exe", 5000);
        s.CreateFile("tools/plugin/plugin.dll", 3000);

        var apps = InstalledApps.FromEntries(
        [
            Entry("Tools", kb: 4, location: Path.Combine(s.Root, "tools")),
            Entry("Plugin", kb: 1, location: Path.Combine(s.Root, "tools", "plugin"))
        ], measureFolders: true);

        Assert.False(apps.Single(a => a.Name == "Tools").SizeMeasured);
        Assert.Equal(3000, apps.Single(a => a.Name == "Plugin").SizeBytes);
    }

    [Fact]
    public void Shared_folders_are_never_measured_as_one_apps_size()
    {
        Assert.False(InstalledApps.IsOwnFolder(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.False(InstalledApps.IsOwnFolder(Path.GetPathRoot(Path.GetTempPath())!));
        Assert.False(InstalledApps.IsOwnFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(InstalledApps.IsOwnFolder(Path.Combine(Path.GetTempPath(), "SomeApp")));
    }

    [Fact]
    public void Install_dates_are_read_as_installers_write_them()
    {
        Assert.Equal(new DateTime(2024, 11, 3), InstalledApps.ParseInstallDate("20241103"));
        Assert.Null(InstalledApps.ParseInstallDate("3/11/2024"));
        Assert.Null(InstalledApps.ParseInstallDate(null));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /S", "C:\\Program Files\\App\\unins000.exe", "/S")]
    [InlineData("MsiExec.exe /X{1234-ABCD}", "msiexec.exe", "/X{1234-ABCD}")]
    [InlineData("C:\\Program Files\\App\\uninstall.exe --remove", "C:\\Program Files\\App\\uninstall.exe", "--remove")]
    [InlineData("C:\\Apps\\u.exe", "C:\\Apps\\u.exe", "")]
    public void Uninstall_commands_are_split_as_Windows_runs_them(string command, string program, string arguments)
    {
        var split = InstalledApps.SplitCommand(command);

        Assert.NotNull(split);
        Assert.Equal(program, split.Value.Program);
        Assert.Equal(arguments, split.Value.Arguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("rundll32 something")]
    [InlineData("\"unterminated")]
    public void A_command_that_cannot_be_understood_is_refused(string? command)
    {
        Assert.Null(InstalledApps.SplitCommand(command));
    }
}
