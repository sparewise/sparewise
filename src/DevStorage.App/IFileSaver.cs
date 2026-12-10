using Microsoft.Win32;

namespace DevStorage.App;

/// <summary>Seam over the save dialog, for the same reason as IFolderPicker:
/// a modal dialog hangs an unattended test run rather than failing it.</summary>
public interface IFileSaver
{
    /// <summary>Returns the chosen path, or null when the user cancels.</summary>
    string? PickSavePath(string suggestedName);
}

public sealed class SystemFileSaver : IFileSaver
{
    public string? PickSavePath(string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            FileName = suggestedName,
            DefaultExt = suggestedName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".md",
            Filter = suggestedName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? "Picture (*.png)|*.png"
                : "Markdown report (*.md)|*.md|Spreadsheet (*.csv)|*.csv"
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
