namespace DevStorage.Tests;

/// <summary>
/// On macOS and Linux the view-model tests cannot compile (they need the WPF
/// app), so the project removes them by name. A new view-model test file that
/// is not added to that list breaks the macOS and Linux builds, which cannot be
/// seen from a Windows run. This catches it on Windows.
/// </summary>
public sealed class CrossPlatformTestListTests
{
    [Fact]
    public void Every_test_file_using_the_app_is_excluded_on_macOS_and_Linux()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "DevStorage.Tests.csproj")))
            folder = folder.Parent is { } parent && Directory.Exists(Path.Combine(parent.FullName, "tests", "DevStorage.Tests"))
                ? new DirectoryInfo(Path.Combine(parent.FullName, "tests", "DevStorage.Tests"))
                : folder.Parent;

        if (folder is null) return; // sources not alongside the binaries

        var project = File.ReadAllText(Path.Combine(folder.FullName, "DevStorage.Tests.csproj"));
        var removed = System.Text.RegularExpressions.Regex.Match(project, "<Compile Remove=\"([^\"]+)\"").Groups[1].Value
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = Directory.EnumerateFiles(folder.FullName, "*.cs")
            .Where(f => File.ReadAllText(f).Contains("using DevStorage." + "App", StringComparison.Ordinal))   // split so this file does not match itself
            .Select(Path.GetFileName)
            .Where(name => !removed.Contains(name!))
            .ToList();

        Assert.True(missing.Count == 0,
            "These use DevStorage.App but are not in the csproj's non-Windows Compile Remove list, " +
            $"so the macOS and Linux builds will fail: {string.Join(", ", missing)}");
    }
}
