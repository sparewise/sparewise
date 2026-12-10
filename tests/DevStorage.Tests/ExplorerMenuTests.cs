using DevStorage.App;
using Microsoft.Win32;

namespace DevStorage.Tests;

/// <summary>"Map with Sparewise" in File Explorer: written under a test key here, never the real menu.</summary>
public sealed class ExplorerMenuTests : IDisposable
{
    private readonly string _keyName = @"Software\Sparewise-Test-" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _root;

    public ExplorerMenuTests() => _root = Registry.CurrentUser.CreateSubKey(_keyName);

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_keyName, throwOnMissingSubKey: false);
    }

    [Fact]
    public void Turning_it_on_adds_both_folder_menus_and_off_removes_everything()
    {
        var menu = new ExplorerMenu(_root, @"C:\Apps\Sparewise.App.exe");
        Assert.False(menu.IsEnabled);

        Assert.Null(menu.Set(true, "Map with Sparewise"));
        Assert.True(menu.IsEnabled);
        using (var cmd = _root.OpenSubKey(@"Software\Classes\Directory\Background\shell\Sparewise\command"))
            Assert.Equal("\"C:\\Apps\\Sparewise.App.exe\" --map \"%V\"", cmd!.GetValue(null));
        Assert.Null(menu.Set(true));   // again: no error, still one entry

        Assert.Null(menu.Set(false));
        Assert.False(menu.IsEnabled);
        Assert.Null(_root.OpenSubKey(@"Software\Classes\Directory\shell\Sparewise"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\Directory\Background\shell\Sparewise"));
    }

    [Fact]
    public void Only_an_existing_folder_after_map_is_taken()
    {
        var temp = Path.GetTempPath();
        Assert.Equal(Path.GetFullPath(temp), ExplorerMenu.FolderToMap(["--map", temp]));
        Assert.Null(ExplorerMenu.FolderToMap(["--map", @"C:\no\such\folder\here"]));
        Assert.Null(ExplorerMenu.FolderToMap(["--map"]));
        Assert.Null(ExplorerMenu.FolderToMap(["--background"]));
    }
}
