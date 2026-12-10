using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class DotnetInstallAnalyzerTests
{
    private readonly DotnetInstallAnalyzer _analyzer = new();

    private static DotnetInstall Install(string component, string version, long size = 100) => new()
    {
        Component = component,
        Version = version,
        Path = $@"C:\fake\{component}\{version}",
        SizeBytes = size,
        Superseded = false
    };

    private static void AddInstall(
        SandboxDirectory sandbox, string component, string version, int bytes)
    {
        var path = Path.Combine(sandbox.Root, "dotnet", component, version);
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path, "payload.bin"), new byte[bytes]);
    }

    [Fact]
    public void An_older_patch_in_the_same_band_is_superseded()
    {
        var marked = DotnetInstallAnalyzer.MarkSuperseded(
            [Install("sdk", "9.0.100"), Install("sdk", "9.0.300")]);

        Assert.True(marked.Single(i => i.Version == "9.0.100").Superseded);
        Assert.False(marked.Single(i => i.Version == "9.0.300").Superseded);
    }

    [Fact]
    public void Different_bands_do_not_supersede_each_other()
    {
        // 8.0 is not made redundant by 9.0: projects target specific bands.
        var marked = DotnetInstallAnalyzer.MarkSuperseded(
            [Install("sdk", "8.0.400"), Install("sdk", "9.0.300")]);

        Assert.All(marked, i => Assert.False(i.Superseded));
    }

    [Fact]
    public void Patch_versions_compare_numerically_not_as_text()
    {
        // 9.0.10 is newer than 9.0.9, though it sorts lower as a string.
        var marked = DotnetInstallAnalyzer.MarkSuperseded(
            [Install("sdk", "9.0.9"), Install("sdk", "9.0.10")]);

        Assert.True(marked.Single(i => i.Version == "9.0.9").Superseded);
        Assert.False(marked.Single(i => i.Version == "9.0.10").Superseded);
    }

    [Fact]
    public void A_preview_ranks_below_the_release_of_the_same_numbers()
    {
        var marked = DotnetInstallAnalyzer.MarkSuperseded(
            [Install("sdk", "10.0.100-preview.1"), Install("sdk", "10.0.100")]);

        Assert.True(marked.Single(i => i.Version.Contains("preview")).Superseded);
        Assert.False(marked.Single(i => i.Version == "10.0.100").Superseded);
    }

    [Fact]
    public void Components_are_tracked_separately()
    {
        // A newer runtime does not supersede an older SDK.
        var marked = DotnetInstallAnalyzer.MarkSuperseded(
        [
            Install("sdk", "9.0.100"),
            Install(@"shared\Microsoft.NETCore.App", "9.0.500")
        ]);

        Assert.All(marked, i => Assert.False(i.Superseded));
    }

    [Fact]
    public async Task Finds_installs_and_sizes_them()
    {
        using var sandbox = new SandboxDirectory();
        AddInstall(sandbox, "sdk", "9.0.100", 5_000);
        AddInstall(sandbox, "sdk", "9.0.300", 6_000);

        var report = await _analyzer.AnalyseAsync([Path.Combine(sandbox.Root, "dotnet")]);

        Assert.Equal(2, report.Installs.Count);
        Assert.Equal(11_000, report.TotalBytes);
        Assert.Equal(5_000, report.SupersededBytes);
    }

    [Fact]
    public async Task A_missing_root_yields_nothing_rather_than_throwing()
    {
        using var sandbox = new SandboxDirectory();

        Assert.Empty((await _analyzer.AnalyseAsync([Path.Combine(sandbox.Root, "absent")])).Installs);
    }

    [Fact]
    public void The_guidance_is_the_official_tool_and_never_a_raw_delete()
    {
        // SDK folders are tracked by the Windows installer. Deleting one by hand
        // leaves the machine believing it is still present, which breaks later
        // installs and repairs.
        var guidance = DotnetInstallReport.UninstallGuidance;

        // The official tool exists for Windows and macOS only; on Linux the
        // package manager is the uninstaller.
        Assert.Contains(OperatingSystem.IsLinux() ? "apt remove" : "dotnet-core-uninstall", guidance);
        Assert.DoesNotContain("rm -", guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("rmdir", guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Remove-Item", guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Shared_runtimes_are_found_on_every_system()
    {
        // The component names carry backslashes for display. On macOS and Linux
        // a backslash is part of a file name, so they once matched nothing.
        using var sandbox = new SandboxDirectory();
        var runtime = Path.Combine(sandbox.Root, "dotnet", "shared", "Microsoft.NETCore.App", "10.0.1");
        Directory.CreateDirectory(runtime);
        File.WriteAllBytes(Path.Combine(runtime, "payload.bin"), new byte[2_000]);

        var report = await _analyzer.AnalyseAsync([Path.Combine(sandbox.Root, "dotnet")]);

        var install = Assert.Single(report.Installs);
        Assert.Equal(@"shared\Microsoft.NETCore.App", install.Component);
        Assert.Equal("10.0.1", install.Version);
    }

    [Fact]
    public void Every_default_root_is_absolute()
    {
        // A relative root is resolved against the current directory, so the
        // tool would report whatever happened to be where it was started.
        Assert.All(DotnetInstallAnalyzer.DefaultRoots, root => Assert.True(Path.IsPathFullyQualified(root), root));
    }

    [Fact]
    public async Task Analysis_changes_nothing_on_disk()
    {
        using var sandbox = new SandboxDirectory();
        AddInstall(sandbox, "sdk", "9.0.100", 1_000);

        var before = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f))).Order().ToList();

        await _analyzer.AnalyseAsync([Path.Combine(sandbox.Root, "dotnet")]);

        var after = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, File.GetLastWriteTimeUtc(f))).Order().ToList();

        Assert.Equal(before, after);
    }
}
