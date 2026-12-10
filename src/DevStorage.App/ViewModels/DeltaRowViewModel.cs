using DevStorage.Core.History;

namespace DevStorage.App.ViewModels;

/// <summary>One line in the "What changed" panel.</summary>
public sealed class DeltaRowViewModel
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => DisplayName + ", " + Change;

    private readonly LocationDelta _delta;

    public DeltaRowViewModel(LocationDelta delta) => _delta = delta;

    // Named as in the list of what was found, so two caches of one browser profile never read the same.
    public string DisplayName => LocationRowViewModel.NameFor(_delta.LocationId, _delta.DisplayName);

    public string Change => _delta.DeltaBytes switch
    {
        > 0 => "+" + LocationRowViewModel.FormatSize(_delta.DeltaBytes),
        < 0 => "-" + LocationRowViewModel.FormatSize(-_delta.DeltaBytes),
        _ => Localizer.T("no change")
    };

    public string Note => _delta.Kind switch
    {
        DeltaKind.Appeared => Localizer.T("new"),
        DeltaKind.Disappeared => Localizer.T("gone"),
        DeltaKind.NotPreviouslyTracked => Localizer.T("tracking"),
        DeltaKind.NoLongerTracked => Localizer.T("untracked"),
        _ => string.Empty
    };

    /// <summary>
    /// Growth is the thing worth noticing, so it is the thing that gets colour.
    /// Shrinkage is stated plainly rather than celebrated: the app did not do it.
    /// </summary>
    public string Colour => HighContrast.IsOn ? HighContrast.TextColour : _delta.DeltaBytes > 0 ? "#FFE0A030" : "#FF7FD88F";
}
