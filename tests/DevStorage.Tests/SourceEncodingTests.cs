namespace DevStorage.Tests;

/// <summary>
/// UTF-8 text re-saved in the wrong encoding turns "·" into "Â·" and "—" into
/// "â€”", which then shows in the window. It happened once through a shell
/// edit; this catches it in every source, window and translation file.
/// </summary>
public sealed class SourceEncodingTests
{
    [Fact]
    public void No_source_file_contains_garbled_characters()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "DevStorage.Core"))) folder = folder.Parent;
        if (folder is null) return;   // sources not alongside the binaries

        string[] patterns = ["*.cs", "*.xaml", "*.json", "*.md"];
        string[] garbled = ["Â·", "â€", "Ã©", "ï»¿ï»¿"];

        var bad = new List<string>();
        foreach (var root in new[] { "src", "tests" })
        foreach (var pattern in patterns)
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder.FullName, root), pattern, SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.EndsWith("SourceEncodingTests.cs", StringComparison.Ordinal)) continue;

            var text = File.ReadAllText(file);
            if (garbled.Any(g => text.Contains(g, StringComparison.Ordinal))) bad.Add(Path.GetRelativePath(folder.FullName, file));
        }

        Assert.True(bad.Count == 0, "Garbled characters (wrong encoding) in: " + string.Join(", ", bad));
    }
}
