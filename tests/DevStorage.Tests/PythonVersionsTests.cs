using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class PythonVersionsTests
{
    [Theory]
    [InlineData("3.12.1", "pyenv", "3.12.1")]
    [InlineData("cpython-3.12.1-windows-x86_64-none", "uv", "3.12.1")]
    [InlineData("Python312", "installer", "3.12")]
    [InlineData("Python39", "installer", "3.9")]
    [InlineData("Launcher", "installer", null)]
    [InlineData("pypy-3.10.14-windows-x86_64-none", "uv", null)]
    public void Reads_the_version_from_each_tool_folder_name(string folder, string manager, string? expected) =>
        Assert.Equal(expected, RuntimeVersions.PythonVersionOf(folder, manager));

    [Fact]
    public async Task Pyenv_versions_are_found_with_the_global_one_in_use_and_older_patches_marked()
    {
        var root = Path.Combine(Path.GetTempPath(), "py-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var v in new[] { "3.11.9", "3.12.1", "3.12.4" })
            {
                Directory.CreateDirectory(Path.Combine(root, v));
                File.WriteAllText(Path.Combine(root, v, OperatingSystem.IsWindows() ? "python.exe" : "python"), "");
            }
            if (!OperatingSystem.IsWindows()) return;

            var found = await RuntimeVersions.FindAsync(new RuntimeVersions.Roots([], [], null, null, [(root, "pyenv")], "3.12.4"));
            var py = found.ToDictionary(v => v.Version);

            Assert.True(py["3.12.4"].InUse);
            Assert.True(py["3.12.1"].Superseded);
            Assert.False(py["3.11.9"].Superseded);
            Assert.Equal("pyenv uninstall 3.12.1", py["3.12.1"].RemoveWith);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
