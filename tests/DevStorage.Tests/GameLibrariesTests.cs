using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Launcher records written here by hand, in each launcher's own format.</summary>
public sealed class GameLibrariesTests
{
    private static void Write(SandboxDirectory s, string relative, string text)
    {
        var full = Path.Combine(s.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public void Steam_games_are_read_from_every_library_with_size_last_played_and_steams_own_uninstall_link()
    {
        using var s = new SandboxDirectory();
        var second = Path.Combine(s.Root, "D", "SteamLibrary");
        Write(s, @"Steam\steamapps\libraryfolders.vdf",
            "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + Path.Combine(s.Root, "Steam").Replace(@"\", @"\\") + "\"\n\t}\n" +
            "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + second.Replace(@"\", @"\\") + "\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"730\"\t\t\"1000\"\n\t\t}\n\t}\n}\n");
        Write(s, @"Steam\steamapps\appmanifest_570.acf",
            "\"AppState\"\n{\n\t\"appid\"\t\t\"570\"\n\t\"name\"\t\t\"Dota 2\"\n\t\"installdir\"\t\t\"dota 2 beta\"\n\t\"SizeOnDisk\"\t\t\"40000000000\"\n\t\"LastPlayed\"\t\t\"1700000000\"\n" +
            "\t\"UserConfig\"\n\t{\n\t\t\"name\"\t\t\"nested must not win\"\n\t}\n}\n");
        Write(s, @"D\SteamLibrary\steamapps\appmanifest_730.acf",
            "\"AppState\"\n{\n\t\"appid\"\t\t\"730\"\n\t\"name\"\t\t\"Counter-Strike 2\"\n\t\"installdir\"\t\t\"Counter-Strike Global Offensive\"\n\t\"SizeOnDisk\"\t\t\"30000000000\"\n}\n");

        var games = GameLibraries.Find(Path.Combine(s.Root, "Steam"), Path.Combine(s.Root, "none"), []);

        Assert.Equal(["Dota 2", "Counter-Strike 2"], games.Select(g => g.Name));
        var dota = games[0];
        Assert.Equal(40_000_000_000, dota.Bytes);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime, dota.LastPlayedUtc);
        Assert.Equal("steam://uninstall/570", dota.RemoveRoute);
        Assert.EndsWith(Path.Combine("steamapps", "common", "dota 2 beta"), dota.InstallPath);
        Assert.Null(games[1].LastPlayedUtc);
        Assert.StartsWith(second, games[1].InstallPath);
    }

    [Fact]
    public void Epic_games_are_read_from_the_launchers_manifests_and_add_ons_are_left_out()
    {
        using var s = new SandboxDirectory();
        Write(s, @"Manifests\A1.item", """{ "DisplayName": "Fortnite", "InstallLocation": "C:\\Program Files\\Epic Games\\Fortnite", "InstallSize": 25000000000, "bIsApplication": true }""");
        Write(s, @"Manifests\B2.item", """{ "DisplayName": "Some add-on", "InstallLocation": "C:\\X", "InstallSize": 5, "bIsApplication": false }""");
        Write(s, @"Manifests\C3.item", "not json");

        var games = GameLibraries.Find(Path.Combine(s.Root, "no-steam"), Path.Combine(s.Root, "Manifests"), []);

        var fortnite = Assert.Single(games);
        Assert.Equal(GameStore.Epic, fortnite.Store);
        Assert.Equal(25_000_000_000, fortnite.Bytes);
        Assert.Equal(@"C:\Program Files\Epic Games\Fortnite", fortnite.InstallPath);
        Assert.Null(fortnite.RemoveRoute);   // Epic has no uninstall link; its launcher is named instead
    }

    [Fact]
    public void Xbox_games_are_measured_by_folder_and_empty_folders_are_skipped()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(@"XboxGames\Forza\Content\data.bin", 5000);
        Directory.CreateDirectory(Path.Combine(s.Root, "XboxGames", "Empty"));

        var games = GameLibraries.Find(Path.Combine(s.Root, "no-steam"), Path.Combine(s.Root, "no-epic"), [Path.Combine(s.Root, "XboxGames")]);

        var forza = Assert.Single(games);
        Assert.Equal(("Forza", 5000L, GameStore.Xbox), (forza.Name, forza.Bytes, forza.Store));
        Assert.Equal("ms-settings:appsfeatures", forza.RemoveRoute);
    }
}
