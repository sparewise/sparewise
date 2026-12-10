using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevStorage.Tests;

/// <summary>
/// The command line's translations (src/DevStorage.Cli/Localization/cli.*.json): every language has every message,
/// with exactly the English placeholders, so a translated line can never throw while formatting or drop a number.
/// </summary>
public sealed class CliTranslationTests
{
    private static string? Folder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "DevStorage.Cli")))
            dir = dir.Parent;
        return dir is null ? null : Path.Combine(dir.FullName, "src", "DevStorage.Cli", "Localization");
    }

    private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled);

    private static string[] Holes(string text) => Placeholder.Matches(text).Select(m => m.Value).Order().ToArray();

    [Fact]
    public void Every_language_has_every_message_with_the_same_placeholders()
    {
        if (Folder() is not { } folder || !Directory.Exists(folder)) return; // sources not alongside the binaries
        var files = Directory.GetFiles(folder, "cli.*.json");
        Assert.Equal(29, files.Length);

        var maps = files.ToDictionary(Path.GetFileName, f => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f))!);
        var english = maps.Values.First().Keys.ToHashSet();
        foreach (var (file, map) in maps)
        {
            Assert.True(english.SetEquals(map.Keys), $"{file} does not have the same messages as the others.");
            foreach (var (key, value) in map)
            {
                Assert.False(string.IsNullOrWhiteSpace(value), $"{file}: '{key}' is empty.");
                Assert.Equal(Holes(key), Holes(value));
            }
        }
    }

    private static readonly Regex Literal = new(@"CliText\.[TF]\(""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);

    [Fact]
    public void Every_message_the_command_line_routes_through_CliText_has_a_translation()
    {
        if (Folder() is not { } folder || !Directory.Exists(folder)) return;
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(folder, "cli.de.json")))!;
        var sources = Directory.GetFiles(Path.GetDirectoryName(folder)!, "*.cs");
        var missing = sources
            .SelectMany(f => Literal.Matches(File.ReadAllText(f)).Select(m => Regex.Unescape(m.Groups[1].Value)))
            .Distinct()
            .Where(k => !map.ContainsKey(k))
            .ToList();
        Assert.True(missing.Count == 0, "Not translated: " + string.Join(" | ", missing));
    }

    [Fact]
    public void The_language_list_and_the_files_match()
    {
        if (Folder() is not { } folder || !Directory.Exists(folder)) return;
        var source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(folder)!, "CliText.cs"));
        var codes = Regex.Match(source, @"Codes\s*=\s*\[([^\]]*)\]").Groups[1].Value
            .Split(',').Select(c => c.Trim().Trim('"')).Where(c => c.Length > 0).Order().ToArray();
        var files = Directory.GetFiles(folder, "cli.*.json").Select(f => Path.GetFileNameWithoutExtension(f)["cli.".Length..]).Order().ToArray();
        Assert.Equal(files, codes);
    }
}
