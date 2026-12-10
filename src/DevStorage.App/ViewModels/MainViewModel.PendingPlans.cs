using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Engine;
using DevStorage.Core.Locations;

namespace DevStorage.App.ViewModels;

/// <summary>A plan an agent made, waiting on Home for a person to approve or dismiss.</summary>
public sealed record PendingPlanRowViewModel(Plan Plan, string Title, string Detail)
{
    public string ApproveName => Localizer.F("Approve the plan: {0}", Title);
    public string DismissName => Localizer.F("Dismiss the plan: {0}", Title);
    public override string ToString() => Title;
}

/// <summary>
/// Plan → approve: when an agent plans a change it was not allowed to make alone, the plan waits here
/// instead of only in the agent's chat. Approve asks once, then applies through the same engine and
/// safety checks as `sparewise apply`; Dismiss drops the plan and changes nothing.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<PendingPlanRowViewModel> PendingPlanRows { get; } = [];
    [ObservableProperty] private bool _hasPendingPlans;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPendingPlansStatus))] private string _pendingPlansStatus = "";
    public bool HasPendingPlansStatus => PendingPlansStatus.Length > 0;

    /// <summary>The result line clears itself after a minute; the change itself is in the log and can be put back.</summary>
    partial void OnPendingPlansStatusChanged(string value)
    {
        if (value.Length == 0 || System.Windows.Application.Current is null) return;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) => { timer.Stop(); if (PendingPlansStatus == value) PendingPlansStatus = ""; };
        timer.Start();
    }

    /// <summary>Where agents' plans are saved; replaceable for tests.</summary>
    public string PendingPlanFolder { get; init; } = PlanStore.DefaultFolder;
    public string PendingAuditPath { get; init; } = PlanStore.DefaultAuditPath;

    /// <summary>Applies an approved plan; the real engine by default, replaceable for tests.</summary>
    public Func<Plan, ApplyOutcome>? ApplyApprovedPlan { get; init; }

    /// <summary>Counts every refresh, so a slow read started earlier never replaces a newer list (an approved plan coming back).</summary>
    private int _pendingPlansTurn;

    /// <summary>The plans folder and audit log as last read, and when: unchanged means nothing new to show.</summary>
    private ((DateTime Changed, int Count) Plans, long Audit, DateTime ReadUtc) _pendingPlansSeen;

    /// <summary>
    /// At start and whenever the window comes to the front, on a worker thread (the audit log only grows). Read again
    /// only when the plans folder or the log changed, or after five minutes because plans also expire by time: a plan
    /// an agent made seconds ago shows the moment the person switches back, without reading the log on every switch.
    /// </summary>
    public async Task RefreshPendingPlansAsync()
    {
        var turn = ++_pendingPlansTurn;
        var seen = _pendingPlansSeen;
        var (stamp, plans) = await Task.Run(() =>
        {
            var (folder, audit) = PendingPlansStamp();
            if (folder == seen.Plans && audit == seen.Audit && DateTime.UtcNow - seen.ReadUtc < TimeSpan.FromMinutes(5))
                return (seen, (IReadOnlyList<Plan>?)null);
            return ((folder, audit, DateTime.UtcNow), ReadPendingPlans());
        });
        if (plans is null || turn != _pendingPlansTurn) return;
        _pendingPlansSeen = stamp;
        ShowPendingPlans(plans);
    }

    /// <summary>The folder's last change and its number of plans (some sync folders do not update the change time), and the log's length.</summary>
    private ((DateTime Changed, int Count) Plans, long Audit) PendingPlansStamp()
    {
        try
        {
            var folder = System.IO.Directory.Exists(PendingPlanFolder)
                ? (System.IO.Directory.GetLastWriteTimeUtc(PendingPlanFolder), System.IO.Directory.EnumerateFiles(PendingPlanFolder, "*.json").Count())
                : default;
            return (folder, System.IO.File.Exists(PendingAuditPath) ? new System.IO.FileInfo(PendingAuditPath).Length : -1);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return (default, -1); }
    }

    private IReadOnlyList<Plan> ReadPendingPlans()
    {
        try { return PendingPlans.List(PendingPlanFolder, PendingAuditPath, DateTime.UtcNow); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// An approved or dismissed plan leaves the card at once, without reading the audit log on the window's thread;
    /// any read already under way is discarded, and the next return to the window reads again.
    /// </summary>
    private void Handled(PendingPlanRowViewModel row)
    {
        _pendingPlansTurn++;
        _pendingPlansSeen = default;
        PendingPlanRows.Remove(row);
        HasPendingPlans = PendingPlanRows.Count > 0;
    }

    public void RefreshPendingPlans()
    {
        _pendingPlansTurn++;
        _pendingPlansSeen = default;   // the next switch back reads again
        ShowPendingPlans(ReadPendingPlans());
    }

    private void ShowPendingPlans(IReadOnlyList<Plan> plans)
    {
        PendingPlanRows.Clear();
        // An agent that plans again on every turn leaves identical plans: one card each, the newest (the list is newest first).
        foreach (var p in plans.DistinctBy(p => string.Join("|", p.Steps.Select(s => $"{s.Action}>{s.Path}"))).Take(5))
        {
            // Shrinking frees only what compression saves, not the folders' whole size.
            var frees = p.Steps.Any(s => s.Action == ActionKind.Compress) ? p.FreesNowBytes : p.PlannedBytes;
            var title = Localizer.F("Free {0} in {1} place(s)", LocationRowViewModel.FormatSize(frees), p.Steps.Count(s => !s.OnlyIfShort));
            var detail = string.Join("\n", p.Steps.Where(s => !s.OnlyIfShort).Take(6)
                .Select(s => $"• {LocationRowViewModel.FormatSize(s.Bytes)}  {Wording.Action(s.Action)}  {s.Name}"));
            PendingPlanRows.Add(new PendingPlanRowViewModel(p, title, detail));
        }
        HasPendingPlans = PendingPlanRows.Count > 0;
    }

    [RelayCommand]
    private async Task ApprovePlanAsync(PendingPlanRowViewModel? row)
    {
        if (row is null) return;
        var p = row.Plan;
        if (!_confirmation.Confirm(Localizer.T("Approve this plan?"),
                Localizer.T("An agent planned this. Nothing has changed yet.") + "\n\n" +
                string.Join("\n", p.Steps.Select(s => $"• {LocationRowViewModel.FormatSize(s.Bytes)}  {Wording.Action(s.Action)}  {s.Path}" +
                    (s.OnlyIfShort ? "  " + Localizer.T("(only if needed)") : ""))) + "\n\n" +
                (p.FullyReversible
                    ? Localizer.T("Everything it does can be put back.")
                    : Localizer.T("What goes to the Recycle Bin comes back from there until the bin is emptied; the rest can be put back here."))))
            return;

        var outcome = await Task.Run(() => (ApplyApprovedPlan ?? ApplyWithEngine)(p));
        AppLog.Info($"Agent plan {p.Id} approved in the window: {(outcome.Applied ? "applied" : outcome.Refusal)}");
        if (outcome.Applied) Handled(row);
        // The figures on Home describe the drive before the plan ran: scan again, as after any clean-up in the window.
        if (outcome.Applied && !IsScanning) await ScanAsync();
        // Compression removes nothing (RemovedBytes counts 0 for it); what it saved is measured separately.
        PendingPlansStatus = outcome.Applied
            ? Localizer.F("Done: {0} freed or set aside.", LocationRowViewModel.FormatSize(outcome.RemovedBytes + outcome.ShrunkBytes))
            : Localizer.F("Not applied: {0}", outcome.Refusal ?? "");
        // The same result card as any clean-up in the window, so an approved agent plan can be shared too.
        if (outcome.Applied && outcome.RemovedBytes + outcome.ShrunkBytes > 0)
            ShowResult(PendingPlansStatus, outcome.Steps.Where(s => s.Step.Action == ActionKind.Recycle).Sum(s => s.RemovedBytes),
                outcome.Steps.All(s => s.Status != StepStatus.Done || s.Step.Action != ActionKind.Recycle));
    }

    [RelayCommand]
    private void DismissPlan(PendingPlanRowViewModel? row)
    {
        if (row is null) return;
        PendingPlans.Dismiss(PendingPlanFolder, row.Plan.Id);
        AppLog.Info($"Agent plan {row.Plan.Id} dismissed in the window.");
        Handled(row);
        PendingPlansStatus = Localizer.T("Dismissed. Nothing was changed.");
    }

    private ApplyOutcome ApplyWithEngine(Plan plan)
    {
        var verdict = PendingPlans.Verdict(CompositeLocationProvider.Default.GetLocations(), new PathResolver());
        var executor = new Executor(new UndoWindow(UndoWindow.DefaultRoot), verdict, PendingAuditPath) { Progress = ReportFreedSoFar };
        return executor.Apply(plan, PlanStore.LoadPolicy(PolicyPath), confirmedByPerson: true);
    }
}
