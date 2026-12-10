using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>One command-line tool installed with npm on Installed apps.</summary>
public sealed record NpmRowViewModel(NpmGlobal Package, string Size, string Detail)
{
    public string Name => Package.Name;
    public string UninstallName => Localizer.F("Uninstall {0}", Package.Name);

    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;
}

/// <summary>
/// Command-line tools installed with <c>npm install -g</c>, which Windows' Installed apps never
/// lists. Each is removed with npm's own <c>npm uninstall -g</c> after one confirmation. The
/// tool's own data folder in your home and anything it set to start at sign-in are named, not
/// touched: they may hold settings or accounts you want to keep.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<NpmRowViewModel> NpmRows { get; } = [];
    [ObservableProperty] private string _npmStatus = "";
    [ObservableProperty] private bool _hasNpm;

    /// <summary>The packages; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyList<NpmGlobal>> ListNpm { get; init; } = () => NpmGlobals.List();

    /// <summary>Runs npm. Replaceable for tests, so a test never uninstalls anything.</summary>
    public NpmGlobals.Runner NpmRunner { get; init; } = NpmGlobals.DefaultRunner;

    private async Task FindNpmGlobalsAsync()
    {
        var packages = await Task.Run(ListNpm);
        NpmRows.Clear();
        foreach (var p in packages)
        {
            var detail = Localizer.F("npm package · version {0}", p.Version);
            if (p.DataFolder is not null)
                detail += " · " + Localizer.F("its data folder {0} holds {1}", p.DataFolder, LocationRowViewModel.FormatSize(p.DataBytes));
            NpmRows.Add(new NpmRowViewModel(p, LocationRowViewModel.FormatSize(p.Bytes), detail));
        }
        HasNpm = packages.Count > 0;
        NpmStatus = packages.Count == 0 ? "" : Localizer.N(packages.Count,
            "{0} command-line tool installed with npm, {1}. Windows' Installed apps does not list these.",
            "{0} command-line tools installed with npm, {1}. Windows' Installed apps does not list these.",
            LocationRowViewModel.FormatSize(packages.Sum(p => p.Bytes)));
    }

    [RelayCommand]
    private async Task UninstallNpmAsync(NpmRowViewModel? row)
    {
        if (row is null) return;
        var p = row.Package;
        if (!_confirmation.Confirm(Localizer.F("Uninstall {0}?", p.Name),
                Localizer.F("This runs npm's own command: {0}. It frees about {1}.", NpmGlobals.UninstallCommand(p.Name), row.Size) +
                (p.DataFolder is null ? "" : "\n\n" + Localizer.F("Its data folder {0} is kept; it may hold settings or accounts.", p.DataFolder))))
            return;

        NpmStatus = Localizer.F("Uninstalling {0}...", p.Name);
        var ok = await NpmGlobals.UninstallAsync(p, NpmRunner);
        AppLog.Info($"npm uninstall -g {p.Name}: {(ok ? "done" : "failed")}");
        await FindNpmGlobalsAsync();

        // Something it set to start at sign-in would now fail at every sign-in: name it.
        if (_startupApps.Count == 0) await ListStartupAppsAsync();
        var shortName = p.Name.Split('/')[^1];
        var startup = _startupApps.FirstOrDefault(a => a.State == StartupState.On &&
            (a.Name.Contains(shortName, StringComparison.OrdinalIgnoreCase) || a.Command.Contains(shortName, StringComparison.OrdinalIgnoreCase)));

        NpmStatus = !ok
            ? Localizer.F("{0} could not be uninstalled. Run {1} in a terminal to see why.", p.Name, NpmGlobals.UninstallCommand(p.Name))
            : Localizer.F("{0} was uninstalled.", p.Name)
              + (startup is null ? "" : " " + Localizer.F("{0} still starts at sign-in; turn it off in the startup list below.", startup.Name))
              + (p.DataFolder is null ? "" : " " + Localizer.F("Its data folder {0} was kept.", p.DataFolder));
    }
}
