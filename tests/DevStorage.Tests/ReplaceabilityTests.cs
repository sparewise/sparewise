using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>"Can it come back?" on a generated drive whose every byte has a known right answer.</summary>
public sealed class ReplaceabilityTests
{
    private static (ReplaceabilityResult Result, SandboxDirectory Drive) MeasureGenerated()
    {
        var d = new SandboxDirectory();
        d.CreateFile("pagefile.sys", 1_000);                                        // Windows: top-of-drive file
        d.CreateFile("Windows/System32/kernel.dll", 2_000);                         // Windows
        d.CreateFile("Windows/Temp/old.tmp", 300);                                  // rebuilds
        d.CreateFile("Program Files/Editor/editor.exe", 4_000);                     // downloadable
        d.CreateFile("Tools/Player/player.exe", 500);                               // downloadable: an installed program's folder
        d.CreateFile("Games/SteamLibrary/steamapps/common/Racer/data.pak", 6_000);  // downloadable
        d.CreateFile("Users/pat/AppData/Local/npm-cache/x.tgz", 700);               // rebuilds: known cache
        d.CreateFile("Users/pat/AppData/Local/Temp/t.tmp", 200);                    // rebuilds
        d.CreateFile("Users/pat/.ollama/models/blob", 9_000);                       // downloadable: AI model
        d.CreateFile("Users/pat/.claude/projects/chat.jsonl", 150);                 // only here: conversations
        d.CreateFile("Users/pat/AppData/Roaming/SomeGame/save.dat", 250);           // only here: unknown app data
        d.CreateFile("Users/pat/Pictures/beach.jpg", 5_000);                        // only here
        d.CreateFile("Users/pat/code/shop/src/app.js", 400);                        // only here
        d.CreateFile("Users/pat/code/shop/node_modules/react/index.js", 800);       // rebuilds
        d.CreateFile("Users/pat/Downloads/report.pdf", 600);                        // only here
        d.CreateFile("Users/pat/Downloads/ChromeSetup.exe", 1_200);                 // downloadable: source recorded
        d.CreateFile("MyStuff/notes.txt", 100);                                     // only here: unknown top folder

        var tree = FolderTreeBuilder.Build(d.Root).Root;
        var known = new (string, Comeback)[]
        {
            (Path.Combine(d.Root, "Users", "pat", "AppData", "Local", "npm-cache"), Comeback.Rebuilds),
            (Path.Combine(d.Root, "Users", "pat", ".ollama", "models"), Comeback.Downloadable),
            (Path.Combine(d.Root, "Users", "pat", ".claude", "projects"), Comeback.OnlyHere)
        };
        var rules = Replaceability.RulesFor(d.Root, known, [Path.Combine(d.Root, "Tools", "Player")]);
        var result = Replaceability.Measure(tree, rules, [(Path.Combine(d.Root, "Users", "pat", "Downloads", "ChromeSetup.exe"), 1_200)]);
        return (result, d);
    }

    [Fact]
    public void Every_byte_lands_in_the_right_part()
    {
        var (r, d) = MeasureGenerated();
        using var _ = d;

        Assert.Equal(3_000, r.Of(Comeback.Windows));
        Assert.Equal(300 + 700 + 200 + 800, r.Of(Comeback.Rebuilds));
        Assert.Equal(4_000 + 500 + 6_000 + 9_000 + 1_200, r.Of(Comeback.Downloadable));
        Assert.Equal(150 + 250 + 5_000 + 400 + 600 + 100, r.Of(Comeback.OnlyHere));
        Assert.Equal(new DirectoryInfo(d.Root).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length), r.Total);
    }

    [Fact]
    public void The_biggest_folders_of_each_part_are_given_to_start_from()
    {
        var (r, d) = MeasureGenerated();
        using var _ = d;

        Assert.EndsWith(Path.Combine(".ollama", "models"), r.Biggest[Comeback.Downloadable][0].Path);
        Assert.Contains(r.Biggest[Comeback.OnlyHere], b => b.Path.EndsWith("Users", StringComparison.Ordinal));
        Assert.Contains(r.Biggest[Comeback.Rebuilds], b => b.Path.EndsWith("node_modules", StringComparison.Ordinal));
    }

    [Fact]
    public void Known_locations_get_a_kind_that_errs_towards_only_here()
    {
        Assert.Equal(Comeback.Rebuilds, Replaceability.KindOf(new("npm", "npm", ArtifactCategory.PackageCache, "x", RegeneratesAutomatically: true)));
        Assert.Equal(Comeback.Downloadable, Replaceability.KindOf(new("m2", "Maven", ArtifactCategory.PackageCache, "x")));
        Assert.Equal(Comeback.Downloadable, Replaceability.KindOf(new("ollama", "Ollama", ArtifactCategory.AiModels, "x")));
        Assert.Equal(Comeback.OnlyHere, Replaceability.KindOf(new("docker", "Docker", ArtifactCategory.Containers, "x")));
        Assert.Equal(Comeback.OnlyHere, Replaceability.KindOf(new("history", "Chats", ArtifactCategory.IdeCache, "x")));
        // Listed under AI, but nobody can download a conversation again.
        Assert.Equal(Comeback.OnlyHere, Replaceability.KindOf(new("codex-sessions", "Codex conversation history", ArtifactCategory.AiModels, "x")));
        Assert.Equal(Comeback.OnlyHere, Replaceability.KindOf(new("claude-code-history", "Claude Code conversation history", ArtifactCategory.AiModels, "x")));
    }

    [Fact]
    public void When_two_rules_name_one_folder_the_safer_reading_wins()
    {
        using var d = new SandboxDirectory();
        d.CreateFile("Program Files/Shared/data.bin", 1_000);
        var tree = FolderTreeBuilder.Build(d.Root).Root;
        var shared = Path.Combine(d.Root, "Program Files", "Shared");

        var r = Replaceability.Measure(tree, [new(shared, Comeback.Rebuilds), new(shared, Comeback.OnlyHere)]);

        Assert.Equal(1_000, r.Of(Comeback.OnlyHere));
    }

    [Fact]
    public void Each_folder_of_the_drive_map_is_coloured_by_what_it_mostly_is()
    {
        using var d = new SandboxDirectory();
        d.CreateFile("Windows/System32/kernel.dll", 2_000);
        d.CreateFile("Program Files/Editor/editor.exe", 4_000);
        d.CreateFile("Users/pat/AppData/Local/npm-cache/x.tgz", 9_000);            // the user's folder is mostly a cache...
        d.CreateFile("Users/pat/Pictures/beach.jpg", 1_000);                       // ...with a little of their own
        d.CreateFile("Users/pat/Documents/cv.docx", 500);
        var tree = FolderTreeBuilder.Build(d.Root).Root;
        var rules = Replaceability.Index(Replaceability.RulesFor(d.Root,
            [(Path.Combine(d.Root, "Users", "pat", "AppData", "Local", "npm-cache"), Comeback.Rebuilds)], []));
        FolderNode Child(FolderNode n, string name) => n.Children.Single(c => c.Name == name);

        Assert.Equal(Comeback.Windows, Replaceability.MostlyOf(Child(tree, "Windows"), rules));
        Assert.Equal(Comeback.Downloadable, Replaceability.MostlyOf(Child(tree, "Program Files"), rules));
        Assert.Equal(Comeback.Rebuilds, Replaceability.MostlyOf(Child(tree, "Users"), rules));
        var pat = Child(Child(tree, "Users"), "pat");
        Assert.Equal(Comeback.OnlyHere, Replaceability.MostlyOf(Child(pat, "Pictures"), rules));
    }
}
