using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DevStorage.Core.Analysis;

namespace DevStorage.App.ViewModels;

/// <summary>One browser extension on the Windows extras page.</summary>
public sealed record ExtensionRowViewModel(string Name, string Detail, string Size)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;
}

/// <summary>
/// Browser extensions in Edge, Chrome and Brave, largest first, with where in the browser to
/// remove each. Shown only: the browser removes an extension and tidies its data itself.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<ExtensionRowViewModel> ExtensionRows { get; } = [];
    [ObservableProperty] private string _extensionsStatus = "";

    /// <summary>Which browsers to look in; null for this PC. Replaceable for tests.</summary>
    public IReadOnlyList<(string Browser, string UserData)>? ExtensionRoots { get; init; }

    private async Task FindExtensionsAsync()
    {
        var found = await BrowserExtensions.FindAsync(ExtensionRoots);
        ExtensionRows.Clear();
        foreach (var e in found.Take(50))
            ExtensionRows.Add(new ExtensionRowViewModel(e.Name,
                $"{e.Browser} · {e.Profile} · {e.Version}" + (e.VersionsKept > 1 ? " · " + Localizer.N(e.VersionsKept, "{0} version kept", "{0} versions kept") : "") +
                " · " + BrowserExtensions.RemoveHow(e.Browser, Localizer.F),
                LocationRowViewModel.FormatSize(e.Bytes)));
        ExtensionsStatus = found.Count == 0
            ? ""
            : Localizer.N(found.Count, "{0} browser extension takes {1}. Remove one you no longer use in its browser.",
                "{0} browser extensions take {1}. Remove the ones you no longer use in their browser.",
                LocationRowViewModel.FormatSize(found.Sum(e => e.Bytes)));
    }
}
