using System.Windows;

namespace DevStorage.App;

/// <summary>
/// Seam over the confirmation dialog, for the same reason as the folder picker:
/// a modal dialog in an unattended test run hangs rather than fails.
/// </summary>
public interface IConfirmation
{
    bool Confirm(string title, string message);
}

public sealed class SystemConfirmation : IConfirmation
{
    public bool Confirm(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning)
            == MessageBoxResult.OK;
}
