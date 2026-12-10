using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>One folder that could move to another drive.</summary>
public sealed record FolderMoveRowViewModel(FolderMoveSuggestion Suggestion, string Title, string Detail)
{
    public string OpenName => Localizer.F("Open the Location tab of {0}", Title);
    public override string ToString() => Title;
}

/// <summary>
/// Free space now, for small drives: big personal folders that fit on another drive, each with
/// a button that opens the folder's own Windows Properties, where the Location tab moves it.
/// Windows does the moving and keeps the folder where apps expect it; this app moves nothing.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<FolderMoveRowViewModel> FolderMoveRows { get; } = [];
    [ObservableProperty] private bool _hasFolderMoves;
    [ObservableProperty] private string _folderMoveStatus = "";

    /// <summary>The person's folders and their totals; this PC by default. Replaceable for tests.</summary>
    public Func<Task<IReadOnlyList<(string Name, string Path, long Bytes)>>> ListPersonalFolders { get; init; } = MeasurePersonalFoldersAsync;

    /// <summary>Drives that can hold a folder; replaceable for tests.</summary>
    public Func<IReadOnlyList<MoveTarget>> ListMoveTargets { get; init; } = FolderMove.Drives;

    /// <summary>The system drive's root; replaceable for tests.</summary>
    public string SystemRoot { get; init; } = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";

    private static async Task<IReadOnlyList<(string, string, long)>> MeasurePersonalFoldersAsync()
    {
        var sizer = new DirectorySizer();
        var found = new List<(string, string, long)>();
        foreach (var (name, folder) in FolderMove.PersonalFolders)
        {
            var path = folder is { } f ? Environment.GetFolderPath(f)
                : DevStorage.Core.KnownFolders.Downloads;
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
            // Totals only, from folder listings: no file is opened or named.
            found.Add((name, path, (await sizer.MeasureAsync(path)).SizeBytes));
        }
        return found;
    }

    private async Task FindFolderMovesAsync()
    {
        var targets = ListMoveTargets();
        FolderMoveRows.Clear();
        // With no second drive there is nothing to suggest, and nothing is measured.
        if (!targets.Any(t => !string.Equals(t.Root, SystemRoot, StringComparison.OrdinalIgnoreCase)))
        {
            HasFolderMoves = false;
            return;
        }

        var folders = await ListPersonalFolders();
        foreach (var s in FolderMove.Suggest(folders, SystemRoot, targets))
        {
            var title = Localizer.T(s.Name);
            var where = s.Target.Removable
                ? Localizer.F("to the card or USB drive {0} ({1} free)", s.Target.Root.TrimEnd('\\'), LocationRowViewModel.FormatSize(s.Target.FreeBytes))
                : Localizer.F("to drive {0} ({1} free)", s.Target.Root.TrimEnd('\\'), LocationRowViewModel.FormatSize(s.Target.FreeBytes));
            FolderMoveRows.Add(new(s, title, LocationRowViewModel.FormatSize(s.Bytes) + " · " + where));
        }
        HasFolderMoves = FolderMoveRows.Count > 0;
        FolderMoveStatus = HasFolderMoves
            ? Localizer.T("In the window that opens, choose the Location tab, then Move, pick a folder on the other drive and choose Yes to move the files. Windows moves them and apps still find them. Keep a card or USB drive plugged in, or the folder is missing until it is back.")
            : "";
    }

    [RelayCommand]
    private void OpenFolderLocation(FolderMoveRowViewModel? row)
    {
        if (row is null) return;
        // Windows' own Properties window for the folder; its Location tab moves a personal folder.
        if (!OpenProperties(row.Suggestion.Path))
            FolderMoveStatus = Localizer.F("The Properties window of {0} could not be opened. Right-click the folder in File Explorer and choose Properties.", row.Title);
    }

    /// <summary>
    /// Opens a folder's Properties window. Process.Start with the "properties" verb fails
    /// ("no application is associated"), so Windows' own SHObjectProperties is used; the window
    /// runs on this app's thread. Replaceable so tests never open a window.
    /// </summary>
    public Func<string, bool> OpenProperties { get; init; } = path => ShObjectProperties(IntPtr.Zero, 2 /* SHOP_FILEPATH */, path, null);

    [System.Runtime.InteropServices.DllImport("shell32.dll", EntryPoint = "SHObjectProperties", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShObjectProperties(IntPtr hwnd, uint objectType, string objectName, string? propertyPage);
}
