using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>
/// "Last used" on Installed apps showed "today" for almost every app: an updater or a background service inside the
/// app's folder had just run. Windows' record of what the person started themselves answers it instead.
/// </summary>
public sealed class UserAssistLaunchesTests
{
    private static byte[] Record(DateTime lastRunUtc)
    {
        var data = new byte[72];
        BitConverter.GetBytes(lastRunUtc.ToFileTimeUtc()).CopyTo(data, 60);
        return data;
    }

    [Fact]
    public void A_recorded_program_start_is_read_with_its_known_folder_expanded()
    {
        var when = new DateTime(2026, 9, 14, 8, 30, 0, DateTimeKind.Utc);
        var name = UserAssistLaunches.Rot13(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Krita\bin\krita.exe");
        var launch = UserAssistLaunches.Parse(UserAssistLaunches.Rot13(name), Record(when));

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Krita\bin\krita.exe"), launch!.Value.Path);
        Assert.Equal(when, launch.Value.LastRunUtc);
    }

    [Fact]
    public void A_per_user_install_under_local_app_data_is_expanded()
    {
        var launch = UserAssistLaunches.Parse(@"{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}\Programs\Editor\editor.exe", Record(DateTime.UtcNow));
        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Editor\editor.exe"), launch!.Value.Path);
    }

    [Theory]
    [InlineData(@"C:\Tools\notes.txt")]               // a document, not a program
    [InlineData("Microsoft.Windows.Explorer")]        // an app ID
    [InlineData(@"relative\app.exe")]                 // not a full path
    public void Anything_but_a_program_path_is_left_out(string name) =>
        Assert.Null(UserAssistLaunches.Parse(name, Record(DateTime.UtcNow)));

    [Fact]
    public void A_short_record_or_one_never_started_is_left_out()
    {
        Assert.Null(UserAssistLaunches.Parse(@"C:\Tools\app.exe", new byte[16]));
        Assert.Null(UserAssistLaunches.Parse(@"C:\Tools\app.exe", new byte[72]));
    }

    [Fact]
    public void Rot13_round_trips_and_leaves_other_characters()
    {
        Assert.Equal(@"P:\Cebtenz Svyrf\nccf.rkr", UserAssistLaunches.Rot13(@"C:\Program Files\apps.exe"));
        Assert.Equal(@"C:\Program Files\apps.exe", UserAssistLaunches.Rot13(UserAssistLaunches.Rot13(@"C:\Program Files\apps.exe")));
    }

    [Fact]
    public void The_newest_start_inside_the_app_folder_counts_and_a_sibling_folder_does_not()
    {
        var launches = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\Apps\Krita\bin\krita.exe"] = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            [@"C:\Apps\Krita\bin\tool.exe"] = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
            [@"C:\Apps\Krita2\krita.exe"] = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        Assert.Equal(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), UserAssistLaunches.NewestIn(launches, @"C:\Apps\Krita"));
        Assert.Null(UserAssistLaunches.NewestIn(launches, @"C:\Apps\Other"));
    }

    [Fact]
    public void An_app_without_a_recorded_folder_is_matched_by_its_uninstallers_folder()
    {
        var when = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var launches = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase) { [@"C:\Apps\Paint\paint.exe"] = when };
        var entry = new UninstallEntry("Paint", null, "1.0", 100, null, null, "\"C:\\Apps\\Paint\\uninst.exe\" /S", null, false, null, null, false);

        var app = Assert.Single(InstalledApps.FromEntries([entry], measureFolders: false, launches: launches));
        Assert.Equal(when, app.LastUsedUtc);
        Assert.Null(InstalledApps.UninstallerFolder("MsiExec.exe /X{1234}"));
        Assert.Null(InstalledApps.UninstallerFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "uninst.exe")));
    }

    /// <summary>A minimal shortcut: header, then LinkInfo with only a local base path (ANSI).</summary>
    private static byte[] Shortcut(string target, bool withIdList = false)
    {
        var path = System.Text.Encoding.ASCII.GetBytes(target + "\0");
        var idList = withIdList ? new byte[] { 4, 0, 0, 0, 0, 0 } : [];   // size 4, then a terminator
        var info = new byte[0x1C + path.Length];
        BitConverter.GetBytes(info.Length).CopyTo(info, 0);
        BitConverter.GetBytes(0x1C).CopyTo(info, 4);
        BitConverter.GetBytes(1).CopyTo(info, 8);
        BitConverter.GetBytes(0x1C).CopyTo(info, 0x10);
        path.CopyTo(info, 0x1C);
        var d = new byte[0x4C];
        BitConverter.GetBytes(0x4C).CopyTo(d, 0);
        BitConverter.GetBytes(withIdList ? 3u : 2u).CopyTo(d, 0x14);
        return [.. d, .. idList, .. info];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shortcuts_local_target_is_read(bool withIdList) =>
        Assert.Equal(@"C:\Apps\Paint\paint.exe", ShortcutTarget.Parse(Shortcut(@"C:\Apps\Paint\paint.exe", withIdList)));

    [Fact]
    public void Not_a_shortcut_or_a_cut_off_one_gives_no_target()
    {
        Assert.Null(ShortcutTarget.Parse(new byte[10]));
        var cut = Shortcut(@"C:\Apps\Paint\paint.exe");
        Assert.Null(ShortcutTarget.Parse(cut[..0x60]));
    }

    [Fact]
    public void A_start_menu_shortcut_record_is_expanded()
    {
        var launch = UserAssistLaunches.Parse(@"{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}\Paint.lnk", Record(DateTime.UtcNow));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Paint.lnk"), launch!.Value.Path);
    }

    [Fact]
    public void File_dates_of_several_apps_read_in_the_same_seconds_are_a_scan_and_dropped()
    {
        var scan = new DateTime(2026, 11, 3, 16, 12, 22, DateTimeKind.Utc);
        InstalledApp App(string name, DateTime when) => new(name, null, null, 1, true, null, when, null, null, false);
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase)
        {
            ["a"] = App("A", scan), ["b"] = App("B", scan.AddSeconds(1)), ["c"] = App("C", scan.AddSeconds(2)),
            ["used"] = App("Used", scan.AddHours(-3)),       // on its own: kept
            ["started"] = App("Started", scan.AddSeconds(1)), // from Windows' start record: never dropped
        };
        InstalledApps.DropScanBursts(apps, new HashSet<string>(["a", "b", "c", "used"], StringComparer.OrdinalIgnoreCase));

        Assert.Null(apps["a"].LastUsedUtc);
        Assert.Null(apps["c"].LastUsedUtc);
        Assert.NotNull(apps["used"].LastUsedUtc);
        Assert.NotNull(apps["started"].LastUsedUtc);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Realtek\\Audio\\RtkAudUService64.exe\"", @"C:\Program Files\Realtek\Audio\RtkAudUService64.exe")]
    [InlineData(@"C:\Program Files (x86)\MSI\MSI Center\MSI.CentralServer.exe -k", @"C:\Program Files (x86)\MSI\MSI Center\MSI.CentralServer.exe")]
    [InlineData(@"system32\drivers\acpi.sys", null)]
    [InlineData(null, null)]
    public void A_services_program_is_read_from_its_image_path(string? imagePath, string? program) =>
        Assert.Equal(program, InstalledApps.ServiceProgram(imagePath));

    [Theory]
    [InlineData("GoogleUpdate.exe", true)]
    [InlineData("crashpad_handler.exe", true)]
    [InlineData("OfficeClickToRun-service.exe", true)]
    [InlineData("unins000.exe", true)]
    [InlineData("Discord.exe", false)]
    [InlineData("krita.exe", false)]
    public void Background_helpers_are_told_apart_by_name(string file, bool helper) =>
        Assert.Equal(helper, InstalledApps.IsHelper(file));
}
