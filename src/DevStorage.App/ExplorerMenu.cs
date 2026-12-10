using Microsoft.Win32;

namespace DevStorage.App;

/// <summary>
/// "Map with Sparewise" on File Explorer's folder menu (right-clicking a folder, or the empty space inside one), as
/// WinDirStat, TreeSize and WizTree offer. Written only when the person turns it on in Settings, for this user only
/// (HKCU\Software\Classes, no admin rights), and removed when turned off or on uninstall. Not offered in the Store
/// copy: Windows keeps a packaged app's registry writes to itself, so Explorer would never see them.
/// </summary>
public sealed class ExplorerMenu(RegistryKey? root = null, string? exePath = null)
{
    private const string VerbName = "Sparewise";
    private static readonly string[] Places = [@"Software\Classes\Directory\shell", @"Software\Classes\Directory\Background\shell"];

    private RegistryKey Root => root ?? Registry.CurrentUser;

    /// <summary>What Explorer runs: this program, mapping the folder that was right-clicked (%V).</summary>
    public string Command => $"\"{exePath ?? Environment.ProcessPath}\" --map \"%V\"";

    public bool IsEnabled
    {
        get
        {
            using var key = Root.OpenSubKey($@"{Places[0]}\{VerbName}\command");
            return key?.GetValue(null) is string value && value.Length > 0;
        }
    }

    /// <summary>Adds or removes the entry; null when it worked, otherwise why Windows refused.</summary>
    /// <param name="label">The words on the menu, in the person's language when it is turned on.</param>
    public string? Set(bool enabled, string label = "Map with Sparewise")
    {
        try
        {
            foreach (var place in Places)
            {
                if (!enabled) { Root.DeleteSubKeyTree($@"{place}\{VerbName}", throwOnMissingSubKey: false); continue; }
                using var verb = Root.CreateSubKey($@"{place}\{VerbName}", writable: true);
                verb.SetValue(null, label, RegistryValueKind.String);
                verb.SetValue("Icon", $"\"{exePath ?? Environment.ProcessPath}\",0", RegistryValueKind.String);
                using var command = verb.CreateSubKey("command", writable: true);
                command.SetValue(null, Command, RegistryValueKind.String);
            }
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return $"Windows did not allow it: {ex.Message}";
        }
    }

    /// <summary>The folder after --map on the command line, when it exists; null otherwise.</summary>
    public static string? FolderToMap(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i].Equals("--map", StringComparison.OrdinalIgnoreCase))
            {
                var folder = args[i + 1].Trim().Trim('"');
                return folder.Length > 0 && System.IO.Directory.Exists(folder) ? System.IO.Path.GetFullPath(folder) : null;
            }
        return null;
    }
}
