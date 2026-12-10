using DevStorage.Core.Advice;

namespace DevStorage.App.ViewModels;

/// <summary>One suggested action, in the ranked plan.</summary>
public sealed class ActionRowViewModel
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Title + ", " + Amount;

    private readonly StorageAction _action;

    public ActionRowViewModel(StorageAction action) => _action = action;

    public string Title => _action.Title;
    public string Detail => _action.Detail;

    /// <summary>
    /// "unknown" rather than a guess. The virtual disk case genuinely cannot be
    /// measured from outside, and showing its footprint here would read as a
    /// promise of that much space.
    /// </summary>
    public string Amount => _action.RecoverableBytes is { } bytes
        ? LocationRowViewModel.FormatSize(bytes)
        : Localizer.T("unknown");

    public string Command => string.Join(Environment.NewLine, _action.Steps);

    public bool HasCommand => _action.Steps.Count > 0;

    /// <summary>Says plainly what undoing it would cost.</summary>
    public string Cost => _action.Reversibility switch
    {
        Reversibility.RebuildsAutomatically => Localizer.T("rebuilds by itself"),
        Reversibility.Redownloadable => Localizer.T("would need downloading again"),
        _ => Localizer.T("not simply undone")
    };

    /// <summary>Amber for anything that is not a measured, reversible win.</summary>
    public string Colour => HighContrast.IsOn ? HighContrast.TextColour :
        _action.Certainty == Certainty.Measured &&
        _action.Reversibility == Reversibility.RebuildsAutomatically
            ? "#FF7FD88F"
            : "#FFE0A030";
}
