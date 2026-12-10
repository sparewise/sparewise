using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Free 20 GB for me": the safest way to an amount, shown before anything changes.
/// Caches that rebuild by themselves come first (they go to the Recycle Bin, after the
/// usual confirmation); if that is not enough, shrinking unused folders is added. Nothing
/// that exists only here is ever part of it. Each part is then done with its own button,
/// so every change still goes through the same confirmation and engine as everywhere else.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private string _freeTargetGb = "10";
    [ObservableProperty] private string _freeTargetSummary = "";
    [ObservableProperty] private bool _hasFreeTargetCaches;

    /// <summary>The caches the plan ticked, one line each.</summary>
    public ObservableCollection<string> FreeTargetCaches { get; } = [];

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task PlanFreeTargetAsync()
    {
        if (!double.TryParse(FreeTargetGb, NumberStyles.Float, CultureInfo.CurrentCulture, out var gb) || gb <= 0 || gb > 100_000)
        {
            FreeTargetSummary = Localizer.T("Enter how much space to free, in GB, for example 20.");
            return;
        }
        var target = (long)(gb * 1024 * 1024 * 1024);

        // The plan is made from a scan; one is run first when there is none yet.
        if (_lastResults.Count == 0) await ScanAsync();
        Section = AppSection.FreeSpace;

        // The engine's planner chooses, as for the CLI and agents: the same safety rules, your
        // excluded folders, lasting savings first, and as little as possible.
        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
        // The unused part of package caches comes first, as for the CLI and agents. Measured on this PC's real scan only.
        var unusedParts = _scanner is DevStorage.Core.Scanning.KnownLocationScanner ? await Task.Run(() => { ForgetCacheAges(); return ListCacheAges(); }) : [];
        var plan = Planner.FreeBytes(ItemBuilder.Build(_lastResults, Locations), target, UndoWindow.DefaultRoot, policy, unusedParts: unusedParts);
        _freeTargetParts = plan.Steps.Where(st => st.ItemId == Removals.UnusedPart && !st.OnlyIfShort).ToList();
        // Spares are for unattended runs; here the person sees and confirms exactly what is ticked.
        // Whole caches only: an unused-part step has the cache's own path, and must not tick the whole cache too.
        var order = plan.Steps.Where(s => !s.OnlyIfShort && s.ItemId != Removals.UnusedPart).Select((s, i) => (s.Path, i)).ToDictionary(p => p.Path, p => p.i, StringComparer.OrdinalIgnoreCase);
        var chosen = Rows.Where(r => r.CanDelete && order.ContainsKey(r.ResolvedPath))
            .GroupBy(r => r.ResolvedPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(r => order[r.ResolvedPath]).ToList();

        foreach (var row in Rows) row.IsSelected = chosen.Contains(row);
        _freeTargetPaths = chosen.Select(r => r.ResolvedPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FreeTargetCaches.Clear();
        foreach (var part in _freeTargetParts) FreeTargetCaches.Add($"{LocationRowViewModel.FormatSize(part.Bytes),10}  {UnusedPartName(part.Name)}");
        foreach (var row in chosen) FreeTargetCaches.Add($"{row.Size,10}  {row.DisplayName}");
        HasFreeTargetCaches = chosen.Count > 0 || _freeTargetParts.Count > 0;

        var fromParts = _freeTargetParts.Sum(p => p.Bytes);
        var fromCaches = chosen.Sum(r => r.SizeBytes) + fromParts;
        long fromShrinking = 0;
        if (fromCaches < target)
        {
            await FindCompressibleAsync();
            fromShrinking = _compressPlan?.FreesNowBytes ?? 0;
        }

        var parts = new List<string>();
        if (_freeTargetParts.Count > 0)
            parts.Add(Localizer.F("Set aside the part of package caches nothing has used for 90 days: {0}. What your projects use stays, and it can be put back.",
                    LocationRowViewModel.FormatSize(fromParts)) + " " +
                // Set aside frees nothing by itself: said here, where someone asked for a number of GB.
                Localizer.T("Its space comes back when it moves on to the Recycle Bin: after the days, or sooner with Move to the Recycle Bin now."));
        if (chosen.Count > 0)
            parts.Add(Localizer.N(chosen.Count,
                "Clear {0} cache that rebuilds by itself: {1}. It goes to the Recycle Bin, and the space comes back when you empty it.",
                "Clear {0} caches that rebuild by themselves: {1}. They go to the Recycle Bin, and the space comes back when you empty it.",
                LocationRowViewModel.FormatSize(fromCaches - fromParts)));
        if (fromShrinking > 0)
            parts.Add(Localizer.F("Shrink folders you have not used in a month: about {0} more, nothing deleted (below).",
                LocationRowViewModel.FormatSize(fromShrinking)));

        // Build folders of projects nobody changed for six months, when the projects were scanned: the person clears
        // them with the button on that list, after its own confirmation.
        var idleBuild = Projects.Where(p => p.IsIdleProject).Sum(p => p.Artifact.SizeBytes);
        if (fromCaches + fromShrinking < target && idleBuild > 0)
            parts.Add(Localizer.F("Build folders of projects unchanged for six months: {0} more (Clear build folders of idle projects, in the projects list).",
                LocationRowViewModel.FormatSize(idleBuild)));

        var total = fromCaches + fromShrinking + (fromCaches + fromShrinking < target ? idleBuild : 0);
        var head = total >= target
            ? Localizer.F("To free {0}:", LocationRowViewModel.FormatSize(target))
            : total > 0
                ? Localizer.F("This frees {0} of the {1} you asked for. The rest is your own files and apps: Can it come back? on Home and Installed apps show where it is.",
                    LocationRowViewModel.FormatSize(total), LocationRowViewModel.FormatSize(target))
                : Localizer.T("Nothing here can be freed right now. Your own files and apps hold the space: Can it come back? on Home and Installed apps show where it is.");

        // One line per part, so each reads on its own beside its own button.
        FreeTargetSummary = string.Join("\n", new[] { head }.Concat(parts.Select(p => "• " + p)));
        FreeTab = FreeTargetTabIndex;
        StatusText = Localizer.T("Nothing was changed. Each part has its own button and asks you first.");
    }

    /// <summary>The folders the last plan chose; ticks in the list can change in between (Smart Care, a new scan).</summary>
    private HashSet<string> _freeTargetPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The unused parts of caches the last plan chose, run through the engine before the whole caches.</summary>
    private List<PlanStep> _freeTargetParts = [];

    [RelayCommand]
    private async Task ClearFreeTargetCachesAsync()
    {
        if (_freeTargetParts.Count > 0)
        {
            var bytes = LocationRowViewModel.FormatSize(_freeTargetParts.Sum(p => p.Bytes));
            if (!_confirmation.Confirm(Localizer.T("Clear unused part"),
                    Localizer.F("Set aside {0}: the files of package caches nothing has read for 90 days?", bytes) + "\n\n" +
                    Localizer.T("The files used recently stay, so the next install does not download everything again.") + " " +
                    Localizer.T("They are set aside first, so you can put them back from Free space now > Set aside.")))
                return;
            var steps = _freeTargetParts;
            var outcome = await Task.Run(() => RemoveThroughEngine(steps, JunkRecycler));
            StatusText = Localizer.F("Set aside {0} from {1}. Put it back from Free space now > Set aside.",
                LocationRowViewModel.FormatSize(outcome.RemovedBytes), string.Join(", ", steps.Select(st => UnusedPartName(st.Name))));
            _freeTargetParts = [];
            if (outcome.RemovedBytes > 0) ShowResult(StatusText, canPutBack: true);
            if (!Rows.Any(r => r.CanDelete && r.SizeBytes > 0 && _freeTargetPaths.Contains(r.ResolvedPath)))
            {
                FreeTargetCaches.Clear();
                HasFreeTargetCaches = false;
                return;
            }
        }
        var still = Rows.Where(r => r.CanDelete && r.SizeBytes > 0 && _freeTargetPaths.Contains(r.ResolvedPath)).ToList();
        if (still.Count == 0)
        {
            // Already cleared elsewhere (Smart Care, or by hand): say so and make the plan again.
            FreeTargetCaches.Clear();
            HasFreeTargetCaches = false;
            await PlanFreeTargetAsync();
            StatusText = Localizer.T("Those caches were already cleared. The plan above is up to date.");
            return;
        }
        foreach (var row in Rows) row.IsSelected = still.Contains(row);
        await DeleteSelectedCommand.ExecuteAsync(null);
        Section = AppSection.FreeSpace;
        if (!Rows.Any(r => r.IsSelected))
        {
            FreeTargetCaches.Clear();
            HasFreeTargetCaches = false;
        }
    }

    /// <summary>The engine names these in English ("pip cache (unused part)"); the window says it in the reader's language.</summary>
    private static string UnusedPartName(string engineName)
    {
        const string suffix = " (unused part)";
        return engineName.EndsWith(suffix, StringComparison.Ordinal)
            ? Localizer.F("{0} (unused part)", Localizer.T(engineName[..^suffix.Length]))
            : Localizer.T(engineName);
    }
}
