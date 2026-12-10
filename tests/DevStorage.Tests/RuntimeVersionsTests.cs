using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Node and Java version folders generated here, laid out as each tool lays them out.</summary>
public sealed class RuntimeVersionsTests
{
    private static RuntimeVersions.Roots Roots(SandboxDirectory s, string? javaHome = null, string? activeNode = null) => new(
        [(Path.Combine(s.Root, "nvm"), "nvm"), (Path.Combine(s.Root, "fnm"), "fnm")],
        [(Path.Combine(s.Root, "Java"), "installer"), (Path.Combine(s.Root, "Microsoft"), "installer"), (Path.Combine(s.Root, ".jdks"), "IntelliJ")],
        javaHome, activeNode);

    private static void Jdk(SandboxDirectory s, string relative, int bytes) => s.CreateFile(Path.Combine(relative, "bin", "java.exe"), bytes);

    [Theory]
    [InlineData("jdk-21.0.2", "21.0.2")]
    [InlineData("jdk-17.0.10.7-hotspot", "17.0.10.7")]
    [InlineData("temurin-21.0.1", "21.0.1")]
    [InlineData("corretto-17.0.9", "17.0.9")]
    [InlineData("zulu17.44.53-ca-jdk17.0.8.1-win_x64", "17.0.8.1")]
    [InlineData("jdk1.8.0_401", "1.8.0.401")]
    [InlineData("Edge", null)]
    public void Jdk_folder_names_give_their_version(string folder, string? version) =>
        Assert.Equal(version, RuntimeVersions.JavaVersionOf(folder));

    [Fact]
    public async Task Node_versions_are_found_with_their_managers_command_and_an_older_patch_is_marked()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(@"nvm\v20.10.0\node.exe", 3000);
        s.CreateFile(@"nvm\v20.11.1\node.exe", 3000);
        s.CreateFile(@"nvm\v18.19.0\node.exe", 2000);
        s.CreateFile(@"nvm\settings.txt", 10);
        s.CreateFile(@"fnm\v22.1.0\installation\node.exe", 1000);

        var found = await RuntimeVersions.FindAsync(Roots(s, activeNode: Path.Combine(s.Root, "nvm", "v20.10.0")));
        var byVersion = found.ToDictionary(v => v.Version);

        Assert.Equal(["18.19.0", "20.10.0", "20.11.1", "22.1.0"], byVersion.Keys.Order());
        Assert.Equal("nvm uninstall 18.19.0", byVersion["18.19.0"].RemoveWith);
        Assert.Equal("fnm uninstall 22.1.0", byVersion["22.1.0"].RemoveWith);
        // 20.10.0 has a newer 20.x beside it, but it is the one in use, so it is never "superseded".
        Assert.True(byVersion["20.10.0"].InUse);
        Assert.False(byVersion["20.10.0"].Superseded);
        Assert.False(byVersion["18.19.0"].Superseded);
    }

    [Fact]
    public async Task Voltas_default_node_is_in_use_and_its_versions_are_not_given_a_command_volta_lacks()
    {
        using var s = new SandboxDirectory();
        var image = Path.Combine(s.Root, "Volta", "tools", "image", "node");
        s.CreateFile(@"Volta\tools\image\node\20.10.0\node.exe", 3000);
        s.CreateFile(@"Volta\tools\image\node\20.11.1\node.exe", 3000);
        s.CreateFile(@"Volta\tools\user\platform.json", 0);
        File.WriteAllText(Path.Combine(s.Root, "Volta", "tools", "user", "platform.json"),
            """{"node":{"runtime":"20.10.0","npm":null}}""");

        var found = await RuntimeVersions.FindAsync(new RuntimeVersions.Roots([(image, "Volta")], [], null, null));
        var byVersion = found.ToDictionary(v => v.Version);

        Assert.True(byVersion["20.10.0"].InUse);            // Volta's default, though an older patch
        Assert.False(byVersion["20.10.0"].Superseded);
        Assert.DoesNotContain("volta uninstall", byVersion["20.11.1"].RemoveWith);
        Assert.Contains(byVersion["20.11.1"].Path, byVersion["20.11.1"].RemoveWith);
    }

    [Fact]
    public async Task Jdks_are_found_only_where_java_exists_and_old_patches_of_the_same_major_are_marked()
    {
        using var s = new SandboxDirectory();
        Jdk(s, @"Java\jdk-17.0.2", 4000);
        Jdk(s, @"Java\jdk-17.0.10", 4000);
        Jdk(s, @"Java\jdk1.8.0_401", 3000);
        Jdk(s, @"Microsoft\jdk-21.0.2.13-hotspot", 5000);
        s.CreateFile(@"Microsoft\Edge\msedge.exe", 9000);            // not a JDK
        s.CreateFile(@"Microsoft\jdk-11-broken\readme.txt", 10);     // no bin\java: not counted
        Jdk(s, @".jdks\corretto-17.0.9", 4000);

        var found = await RuntimeVersions.FindAsync(Roots(s, javaHome: Path.Combine(s.Root, "Microsoft", "jdk-21.0.2.13-hotspot")));
        var java = found.Where(v => v.Kind == RuntimeKind.Java).ToDictionary(v => v.Version);

        Assert.Equal(["1.8.0.401", "17.0.10", "17.0.2", "17.0.9", "21.0.2.13"], java.Keys.Order());
        Assert.True(java["17.0.2"].Superseded);
        Assert.True(java["17.0.9"].Superseded);
        Assert.False(java["17.0.10"].Superseded);
        Assert.False(java["1.8.0.401"].Superseded);   // 1.8 is Java 8, not Java 1
        Assert.True(java["21.0.2.13"].InUse);
        Assert.Equal("IntelliJ IDEA: File > Project Structure > SDKs", java["17.0.9"].RemoveWith);
        Assert.Equal("Settings > Apps > Installed apps", java["17.0.2"].RemoveWith);
    }
}


/// <summary>Rust toolchains laid out as rustup keeps them; the default from settings.toml is in use.</summary>
public sealed class RustToolchainTests
{
    [Fact]
    public async Task Each_toolchain_is_listed_with_rustup_uninstall_and_the_default_is_in_use()
    {
        using var s = new SandboxDirectory();
        foreach (var name in new[] { "stable-x86_64-pc-windows-msvc", "nightly-2026-09-01-x86_64-pc-windows-msvc", "nightly-2026-10-01-x86_64-pc-windows-msvc", "1.78.0-x86_64-pc-windows-msvc" })
            s.CreateFile(Path.Combine("toolchains", name, "bin", "rustc.exe"), 10);
        s.CreateFile(Path.Combine("toolchains", "not-a-toolchain", "readme.txt"), 1);
        File.WriteAllText(Path.Combine(s.Root, "settings.toml"), "version = \"12\"\ndefault_toolchain = \"stable-x86_64-pc-windows-msvc\"\n");

        var roots = new RuntimeVersions.Roots([], [], null, null, RustToolchains: Path.Combine(s.Root, "toolchains"),
            DefaultRustToolchain: RuntimeVersions.RustupDefault(Path.Combine(s.Root, "settings.toml")));
        var found = (await RuntimeVersions.FindAsync(roots)).Where(v => v.Kind == RuntimeKind.Rust).ToDictionary(v => v.Version);

        Assert.Equal(4, found.Count);
        Assert.True(found["stable-x86_64-pc-windows-msvc"].InUse);
        Assert.False(found["stable-x86_64-pc-windows-msvc"].Superseded);          // stable is not a patch of nightly
        Assert.True(found["nightly-2026-09-01-x86_64-pc-windows-msvc"].Superseded);  // an older dated nightly
        Assert.False(found["nightly-2026-10-01-x86_64-pc-windows-msvc"].Superseded);
        Assert.False(found["1.78.0-x86_64-pc-windows-msvc"].Superseded);
        Assert.Equal("rustup toolchain uninstall 1.78.0-x86_64-pc-windows-msvc", found["1.78.0-x86_64-pc-windows-msvc"].RemoveWith);
    }
}
