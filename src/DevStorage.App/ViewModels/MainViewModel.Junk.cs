using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Windows junk on the Windows extras page: temporary files untouched for a week, Windows' error
/// reports and crash dumps, cleaned in one go to the Recycle Bin after one confirmation. Files in
/// use, or changed since they were found, are left.
/// </summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<JunkFile> _junk = [];

    [ObservableProperty] private string _junkStatus = "";
    [ObservableProperty] private bool _hasJunk;

    /// <summary>Where junk is looked for; null for this PC. Replaceable for tests.</summary>
    public WindowsJunk.Roots? JunkRoots { get; init; }

    /// <summary>Where junk goes. Replaceable for tests.</summary>
    public IRecycler JunkRecycler { get; init; } = new Recycler();

    private async Task FindJunkAsync()
    {
        // A busy Temp folder takes several seconds to read: the card says it is looking rather than sitting empty.
        if (_junk.Count == 0) JunkStatus = Localizer.T("Looking for old temporary files, error reports and crash dumps...");
        _junk = await WindowsJunk.FindAsync(DateTime.UtcNow, JunkRoots);
        HasJunk = _junk.Count > 0;
        JunkStatus = _junk.Count == 0
            ? Localizer.T("No old temporary files, error reports or crash dumps.")
            : Localizer.N(_junk.Count,
                "{0} old temporary file, error report or crash dump: {1}. Windows does not need it.",
                "{0} old temporary files, error reports and crash dumps: {1}. Windows does not need them.",
                LocationRowViewModel.FormatSize(_junk.Sum(j => j.Bytes)));
    }

    [RelayCommand]
    private async Task CleanJunkAsync()
    {
        if (_junk.Count == 0) return;
        var size = LocationRowViewModel.FormatSize(_junk.Sum(j => j.Bytes));
        if (!_confirmation.Confirm(Localizer.T("Clean Windows junk"),
                Localizer.F("Move {0} of old temporary files, error reports and crash dumps to the Recycle Bin?", size) + "\n\n" +
                Localizer.T("Temporary files are only taken when untouched for a week. A file a program is using is left where it is. The space comes back when you empty the Recycle Bin.")))
            return;

        var files = _junk;
        var recycler = JunkRecycler;
        var outcome = await Task.Run(() => RemoveThroughEngine(files.Select(Removals.JunkFile), recycler));
        var result = new JunkCleanResult(outcome.Steps.Count(s => s.Status == StepStatus.Done), outcome.RemovedBytes,
            outcome.Steps.Count(s => s.Status != StepStatus.Done));
        AppLog.Info($"Windows junk: {result.Moved} files ({result.MovedBytes:N0} bytes) to the Recycle Bin, {result.Left} left (run {outcome.RunId})");

        await FindJunkAsync();
        JunkStatus = Localizer.F("Moved {0} to the Recycle Bin.", LocationRowViewModel.FormatSize(result.MovedBytes)) +
            (result.Left > 0 ? " " + Localizer.N(result.Left, "{0} file was left: in use or changed.", "{0} files were left: in use or changed.") : "") +
            " " + Localizer.T("The space comes back when the bin is emptied.");
    }
}
