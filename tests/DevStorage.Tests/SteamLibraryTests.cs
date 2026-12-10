using DevStorage.Core.Locations;

namespace DevStorage.Tests;

/// <summary>A generated Steam folder and library list; never this PC's Steam.</summary>
public sealed class SteamLibraryTests
{
    [Fact]
    public void Every_library_in_Steams_own_list_offers_its_shader_cache_and_nothing_else()
    {
        using var s = new SandboxDirectory();
        var steam = Path.Combine(s.Root, "Steam");
        var second = Path.Combine(s.Root, "Games", "SteamLibrary");
        var missing = Path.Combine(s.Root, "Gone", "SteamLibrary");
        s.CreateFile(Path.Combine("Games", "SteamLibrary", "steamapps", "shadercache", "570", "cache.bin"), 1000);
        s.CreateFile(Path.Combine("Games", "SteamLibrary", "steamapps", "common", "Game", "game.exe"), 1000);
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
                "0" { "path" "{{steam.Replace(@"\", @"\\")}}" }
                "1" { "path" "{{second.Replace(@"\", @"\\")}}" }
                "2" { "path" "{{missing.Replace(@"\", @"\\")}}" }
            }
            """);

        var found = Assert.Single(new SteamLibraryProvider(steam).GetLocations());

        Assert.Equal(Path.Combine(second, "steamapps", "shadercache"), found.PathTemplate);
        Assert.StartsWith(SteamLibraryProvider.IdPrefix, found.Id);
        Assert.True(found.RegeneratesAutomatically);
        Assert.NotNull(PlainLanguage.For(found.Id));
    }

    [Fact]
    public void A_Steam_shader_cache_outside_the_profile_can_be_cleared_but_nothing_else_there()
    {
        var steam = new DevStorage.Core.Models.ArtifactLocation("steam-shadercache:d:\\steamlibrary\\steamapps\\shadercache", "Steam shader cache (D:)",
            DevStorage.Core.Models.ArtifactCategory.PackageCache, @"D:\SteamLibrary\steamapps\shadercache", RegeneratesAutomatically: true);
        Assert.True(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(steam, @"D:\SteamLibrary\steamapps\shadercache").CanDelete);
        Assert.True(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(steam, @"C:\Program Files (x86)\Steam\steamapps\shadercache").CanDelete);

        // The same id pointed anywhere else, and other ids pointed at a shader cache, stay refused.
        Assert.False(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(steam, @"D:\SteamLibrary\steamapps\common").CanDelete);
        Assert.False(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(steam, @"\\server\share\steamapps\shadercache").CanDelete);
        Assert.False(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(steam, @"D:\a\..\steamapps\shadercache").CanDelete);
        var other = steam with { Id = "npm-cache" };
        Assert.False(DevStorage.Core.Cleanup.CleanupSafety.Evaluate(other, @"D:\SteamLibrary\steamapps\shadercache").CanDelete);
    }

    [Fact]
    public void Without_Steam_nothing_is_offered()
    {
        using var s = new SandboxDirectory();
        Assert.Empty(new SteamLibraryProvider(Path.Combine(s.Root, "NoSteam")).GetLocations());
    }
}
