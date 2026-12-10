using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Compression;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Engine;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Free space now, remove nothing": compress cold folders in place through the
/// engine, with a one-click undo. The only action that returns space
/// immediately without taking anything away.
/// </summary>
public sealed partial class MainViewModel
{
    private Plan? _compressPlan;
    private string? _lastCompressRunId;

    /// <summary>Estimates a folder's saving fraction. Replaceable for tests.</summary>
    /// <summary>The NuGet packages folder to judge; null for the default. Replaceable for tests.</summary>
    public string? NuGetPackagesFolder { get; init; }

    public Func<string, double> CompressionEstimator { get; init; } =
        path => WofCompressor.Estimate(path, 16L * 1024 * 1024).SavingFraction;

    /// <summary>
    /// Creates the executor that applies plans, given the window's own safety
    /// verdict. Tests replace the Recycle Bin or compressor with fakes, but always
    /// receive the real verdict, so they cannot bypass the safety rules.
    /// </summary>
    public Func<Func<string, string, CleanupVerdict>, Executor> ExecutorFactory { get; init; } =
        verdict => new Executor(new UndoWindow(UndoWindow.DefaultRoot), verdict, PlanStore.DefaultAuditPath);

    private Executor CreateExecutor()
    {
        var executor = ExecutorFactory((_, path) => VerdictFor(path));
        executor.Progress = ReportFreedSoFar;
        return executor;
    }

    /// <summary>
    /// The rules for changes the person makes in the window: their "Never touch these folders" (and the
    /// organization's) hold here as they do for agents, and the engine checks them again at every step.
    /// The rest of the policy is about running unattended, which the window never does.
    /// </summary>
    private Policy PersonsPolicy() => Policy.Default with { ExcludedPaths = PlanStore.LoadPolicy(PolicyPath).ExcludedPaths };

    /// <summary>The live line while a clean-up runs: what has gone so far, and how many steps are left.</summary>
    private void ReportFreedSoFar(long bytes, int done, int total) =>
        StatusText = Localizer.F("Moved so far: {0} ({1} of {2} done)", LocationRowViewModel.FormatSize(bytes), done, total);

    /// <summary>
    /// The one way the window removes anything that is not a scanned location (junk files, empty
    /// folders, app leftovers, moved originals): through the engine, which checks each against its
    /// rule again, records it in the audit log and measures the result.
    /// </summary>
    private ApplyOutcome RemoveThroughEngine(IEnumerable<PlanStep> steps, IRecycler recycler)
    {
        var rules = new RemovalRules
        {
            JunkRoots = JunkRoots ?? WindowsJunk.DefaultRoots(),
            LeftoverRoots = LeftoverRoots,
            TidyProtectedRoots = TidyProtectedRoots,
            HuggingFaceHub = HuggingFaceHubFolder ?? RemovalRules.Default.HuggingFaceHub,
            LmStudioRoots = LmStudioModelsFolders ?? RemovalRules.Default.LmStudioRoots
        };
        var executor = new Executor(new UndoWindow(UndoWindow.DefaultRoot),
            (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Not a removal this window makes." },
            PlanStore.DefaultAuditPath, recycler, rules: rules) { Progress = ReportFreedSoFar };
        return executor.Apply(Removals.Plan(steps), PersonsPolicy(), confirmedByPerson: true);
    }

    public ObservableCollection<string> CompressSteps { get; } = [];

    [ObservableProperty]
    private string _compressSummary = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompressFoldersCommand))]
    private bool _hasCompressPlan;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCompressionCommand))]
    private bool _canUndoCompression;

    [ObservableProperty]
    private bool _showCompressPanel;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task FindCompressibleAsync()
    {
        Section = AppSection.FreeSpace;
        FreeTab = ShrinkTabIndex;
        ShowCompressPanel = true;

        if (_lastResults.Count == 0)
        {
            StatusText = Localizer.T("Scan first, then look for folders to shrink.");
            CompressSummary = StatusText;
            return;
        }

        IsScanning = true;
        StatusText = Localizer.T("Checking folders you have not used in a month to see how much they would shrink...");

        try
        {
            var items = ItemBuilder.Build(_lastResults, Locations, null, _lastAccess);
            var estimator = CompressionEstimator;
            _compressPlan = await Task.Run(() => Planner.CompressCold(items, estimator));

            CompressSteps.Clear();
            foreach (var step in _compressPlan.Steps)
                CompressSteps.Add($"{LocationRowViewModel.FormatSize(step.FreesNowBytes),10}  {step.Name}  ({step.Reason})");

            HasCompressPlan = _compressPlan.Steps.Count > 0;
            ShowCompressPanel = true;
            CompressSummary = HasCompressPlan
                ? Localizer.F("Shrinking these frees about {0} now. Nothing is deleted: Windows stores the files in less space, like a zip file, but they stay where they are and open as normal. Undo puts them back to full size.",
                    LocationRowViewModel.FormatSize(_compressPlan.FreesNowBytes))
                : Localizer.T("No folder is both unused for a month and would shrink enough to be worth it.");
            StatusText = HasCompressPlan ? Localizer.T("Look over the folders below, then choose Shrink.") : CompressSummary;
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasCompressPlan))]
    private async Task CompressFoldersAsync()
    {
        if (_compressPlan is null || _compressPlan.Steps.Count == 0) return;

        var confirmed = _confirmation.Confirm(
            Localizer.T("Shrink folders"),
            Localizer.F("Shrink {0} folder(s), freeing about {1}?", _compressPlan.Steps.Count,
                LocationRowViewModel.FormatSize(_compressPlan.FreesNowBytes)) + "\n\n" +
            Localizer.T("Nothing is deleted or moved. Files open exactly as before. If a program later changes a file, Windows simply stores that file at full size again. Undo puts everything back to full size."));

        if (!confirmed) return;

        IsScanning = true;
        StatusText = Localizer.T("Shrinking...");

        try
        {
            var plan = _compressPlan;
            var outcome = await Task.Run(() => CreateExecutor().Apply(plan, PersonsPolicy(), confirmedByPerson: true));

            if (!outcome.Applied)
            {
                StatusText = Localizer.F("Not shrunk: {0}", outcome.Refusal);
                return;
            }

            _lastCompressRunId = outcome.RunId;
            CanUndoCompression = outcome.Steps.Any(s => s.Status == StepStatus.Done);

            var failed = outcome.Steps.Count(s => s.Status != StepStatus.Done);
            var result = (failed > 0
                    ? Localizer.F("Shrank {0} folder(s); {1} could not be.", outcome.Steps.Count - failed, failed)
                    : Localizer.F("Shrank {0} folder(s).", outcome.Steps.Count)) +
                " " + Localizer.T("The saving shown after the next scan is measured, not estimated.");
            StatusText = result + " " +
                         Localizer.F("To undo after closing this window: {0}", $"sparewise undo {outcome.RunId}");

            if (outcome.Steps.Count > failed) ShowResult(result);

            HasCompressPlan = false;
            _compressPlan = null;
            AppLog.Info($"Compression run {outcome.RunId} from the window");
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndoCompression))]
    private async Task UndoCompressionAsync()
    {
        if (_lastCompressRunId is null) return;

        IsScanning = true;
        StatusText = Localizer.T("Putting files back to full size...");

        try
        {
            var runId = _lastCompressRunId;
            var results = await Task.Run(() => CreateExecutor().UndoCompression(runId));
            var failed = results.Count(r => !r.Result.Succeeded);

            StatusText = failed == 0
                ? Localizer.F("Put {0} folder(s) back to full size. Everything is as it was.", results.Count)
                : Localizer.F("Put {0} folder(s) back to full size; {1} could not be.", results.Count - failed, failed);

            CanUndoCompression = failed > 0;
            if (failed == 0) _lastCompressRunId = null;
        }
        finally
        {
            IsScanning = false;
        }
    }
}
