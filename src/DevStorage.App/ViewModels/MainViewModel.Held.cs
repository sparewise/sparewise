using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One item in the undo window: what it was, how big, when it was set aside and until when it can be put back.</summary>
public sealed record HeldRowViewModel(string Id, string Name, string Size, string Detail)
{
    public override string ToString() => $"{Name}, {Size}";
}

/// <summary>
/// The undo window in the window: everything an AI assistant, autopilot or a plan set aside, listed with when it
/// will be released, and put back with one button each. Putting back never overwrites what a program has made since.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<HeldRowViewModel> HeldRows { get; } = [];
    [ObservableProperty] private bool _hasHeld;
    [ObservableProperty] private string _heldStatus = "";
    [ObservableProperty] private string _heldSummary = "";

    /// <summary>The undo window; this PC's by default. Replaceable for tests.</summary>
    public Func<UndoWindow> OpenUndoWindow { get; init; } = () => new UndoWindow(UndoWindow.DefaultRoot);

    private void LoadHeld()
    {
        var undo = OpenUndoWindow();
        // A hold a crash or power cut interrupted is settled first, so it shows here and can be put back.
        // Until now only the command line did this, and such an item stayed invisible in the window.
        try { undo.Recover(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn($"Undo window recovery: {ex.Message}"); }
        var items = undo.List().Where(i => i.State == HoldState.Held).OrderByDescending(i => i.HeldAtUtc).ToList();
        HeldRows.Clear();
        foreach (var i in items)
        {
            var detail = Localizer.F("Set aside {0}; put back any time until {1}.",
                i.HeldAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                i.ExpiresAtUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture));
            if (i.Partial)
                detail += " " + Localizer.N(i.LeftInUse, "{0} item stayed in place because a program had it open.",
                    "{0} items stayed in place because a program had them open.");
            HeldRows.Add(new HeldRowViewModel(i.Id, i.DisplayName, LocationRowViewModel.FormatSize(i.Bytes), detail));
        }
        HasHeld = HeldRows.Count > 0;
        HeldSummary = HasHeld
            ? Localizer.F("{0} set aside. It can all be put back exactly as it was.", LocationRowViewModel.FormatSize(items.Sum(i => i.Bytes)))
            : "";
        PutBackAllCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void PutBack(HeldRowViewModel? row)
    {
        if (row is null) return;
        var result = OpenUndoWindow().Restore(row.Id);
        AppLog.Info($"Put back {row.Id}: {(result.Restored ? "done" : result.Problem.ToString())}");
        HeldStatus = result.Restored ? Localizer.F("{0} is back where it was.", row.Name) : Explain(row.Name, result);
        LoadHeld();
    }

    /// <summary>
    /// Moves one set-aside item on to the Recycle Bin now instead of after its days, after one plain confirmation:
    /// set-aside items still use the drive, so this is the way to get their space back sooner. Never permanent.
    /// </summary>
    [RelayCommand]
    private void ToRecycleBinNow(HeldRowViewModel? row)
    {
        if (row is null) return;
        if (!_confirmation.Confirm(Localizer.T("Move to the Recycle Bin now"),
                Localizer.F("Move {0} ({1}) to the Recycle Bin now?", row.Name, row.Size) + "\n\n" +
                Localizer.T("Set-aside items still use the drive. In the Recycle Bin they can still be restored, and their space comes back when the bin is emptied.")))
            return;
        var moved = OpenUndoWindow().ToRecycleBin(row.Id);
        AppLog.Info($"Set-aside {row.Id} to the Recycle Bin: {(moved ? "done" : "refused")}");
        HeldStatus = moved
            ? Localizer.F("{0} is in the Recycle Bin. Its space comes back when the bin is emptied.", row.Name)
            : Localizer.F("{0} stayed set aside: the Recycle Bin did not take it. It can still be put back.", row.Name);
        LoadHeld();
    }

    private bool CanPutBackAll() => HeldRows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanPutBackAll))]
    private void PutBackAll()
    {
        var undo = OpenUndoWindow();
        var rows = HeldRows.ToList();
        var back = 0;
        var problems = new List<string>();
        foreach (var row in rows)
        {
            var result = undo.Restore(row.Id);
            if (result.Restored) back++;
            else problems.Add(Explain(row.Name, result));
        }
        AppLog.Info($"Put back all: {back} of {rows.Count}");
        HeldStatus = problems.Count == 0
            ? Localizer.N(back, "{0} item is back where it was.", "{0} items are back where they were.")
            : Localizer.N(back, "{0} item is back where it was.", "{0} items are back where they were.") + " " + string.Join(" ", problems);
        LoadHeld();
    }

    private static string Explain(string name, RestoreResult result) => result.Problem switch
    {
        RestoreProblem.OriginalRebuilt => Localizer.F("{0} was not put back: the program has already made a new one in its place. Nothing was overwritten.", name),
        RestoreProblem.NamesTaken => Localizer.F("Part of {0} was not put back: the program has made new files with the same names. Nothing was overwritten.", name),
        RestoreProblem.CopyMissing or RestoreProblem.NotFound => Localizer.F("{0} is no longer set aside.", name),
        _ => Localizer.F("{0} could not be put back now. Close any program using it and try again.", name)
    };
}
