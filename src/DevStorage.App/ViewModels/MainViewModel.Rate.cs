using System.IO;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Rate Sparewise" on the result card, in the Microsoft Store copy only: after a clean-up that freed space,
/// until the person has used it once. It opens the Store's own review page; nothing is sent by the app.
/// </summary>
public partial class MainViewModel
{
    public const string StoreProductId = "9NHXHFH3CF1B";

    public string RatedMarkerPath { get; init; } = Path.Combine(AppPaths.DataDirectory, "rated-in-store");

    /// <summary>Replaceable for tests: whether this copy came from the Microsoft Store.</summary>
    public Func<bool> IsStoreCopy { get; init; } = () => StorePackage.IsPackaged;

    public bool HasRateButton => IsStoreCopy() && HasResultMessage && _resultFreedSpace && !File.Exists(RatedMarkerPath);

    [RelayCommand]
    private void RateInStore()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "ms-windows-store://review/?ProductId=" + StoreProductId) { UseShellExecute = true });
            Directory.CreateDirectory(Path.GetDirectoryName(RatedMarkerPath)!);
            File.WriteAllText(RatedMarkerPath, DateTime.UtcNow.ToString("o"));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Could not open the Store review page", ex);
        }
        OnPropertyChanged(nameof(HasRateButton));
    }
}
