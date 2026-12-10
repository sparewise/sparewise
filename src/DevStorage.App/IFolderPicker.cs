using Microsoft.Win32;

namespace DevStorage.App;

/// <summary>
/// Seam over the folder dialog so the view models stay testable — a modal dialog
/// in a test runner hangs rather than fails, which is worse.
/// </summary>
public interface IFolderPicker
{
    /// <summary>Returns the chosen folder, or null when the user cancels.</summary>
    string? PickFolder(string title);
}

public sealed class SystemFolderPicker : IFolderPicker
{
    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}
