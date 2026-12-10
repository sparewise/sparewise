using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class UsedInstallersTests
{
    private static InstalledApp App(string name, DateTime? installed = null) =>
        new(name, null, null, 0, false, installed, null, null, null, false);

    private static readonly InstalledApp[] Installed =
    [
        App("Zoom Workplace"), App("Google Chrome"), App("Microsoft Visual Studio Code (User)"), App("Node.js"),
        App("Python 3.11.4 (64-bit)", new DateTime(2023, 6, 1)), App("Python 3.12.1 (64-bit)", new DateTime(2024, 1, 5)),
        App("Git"), App("Microsoft Teams"), App("Notepad++ (64-bit x64)"), App("7-Zip 23.01 (x64)"), App("Docker Desktop")
    ];

    [Theory]
    [InlineData("ZoomInstallerFull.exe", "Zoom Workplace")]
    [InlineData("ChromeSetup.exe", "Google Chrome")]
    [InlineData("VSCodeUserSetup-x64-1.93.1.exe", "Microsoft Visual Studio Code (User)")]
    [InlineData("node-v20.11.0-x64.msi", "Node.js")]
    [InlineData("python-3.12.1-amd64.exe", "Python 3.12.1 (64-bit)")]   // the most recently installed of two
    [InlineData("Git-2.43.0-64-bit.exe", "Git")]
    [InlineData("Teams_windows_x64.exe", "Microsoft Teams")]
    [InlineData("npp.8.6.Installer.x64.exe", "Notepad++ (64-bit x64)")]
    [InlineData("7z2301-x64.exe", "7-Zip 23.01 (x64)")]
    [InlineData("Docker Desktop Installer.exe", "Docker Desktop")]
    public void Installers_for_installed_programs_are_matched(string file, string app)
    {
        Assert.Equal(app, UsedInstallers.Match(file, Installed)?.Name);
    }

    [Theory]
    [InlineData("GoogleDriveSetup.exe")]      // a vendor word alone is not the program
    [InlineData("MicrosoftEdgeSetup.exe")]
    [InlineData("SteamSetup.exe")]            // not installed
    [InlineData("setup.exe")]                 // says nothing
    [InlineData("photo-editor.exe")]          // no whole-word match
    [InlineData("installer_x64_v2.msi")]
    public void Uncertain_or_uninstalled_installers_are_not_matched(string file)
    {
        Assert.Null(UsedInstallers.Match(file, Installed));
    }

    [Fact]
    public void Only_large_installers_at_the_top_of_downloads_are_listed_and_nothing_changes()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("ZoomInstallerFull.exe", 6 * 1024 * 1024);
        s.CreateFile("ChromeSetup.exe", 1024);                       // too small to matter
        s.CreateFile("python-3.12.1-amd64.exe", 7 * 1024 * 1024);
        s.CreateFile("notes.pdf", 9 * 1024 * 1024);                  // not an installer
        s.CreateFile("old/node-v20.11.0-x64.msi", 8 * 1024 * 1024);  // the person's own sub-folder
        var before = Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories).Length;

        var found = UsedInstallers.Find(s.Root, Installed);

        Assert.Equal(["python-3.12.1-amd64.exe", "ZoomInstallerFull.exe"], found.Select(f => Path.GetFileName(f.Path)));
        Assert.Equal("Zoom Workplace", found[1].AppName);
        Assert.Equal(before, Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories).Length);
    }
}
