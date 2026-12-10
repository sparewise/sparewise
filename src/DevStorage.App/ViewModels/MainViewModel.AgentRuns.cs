using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Engine;

namespace DevStorage.App.ViewModels;

/// <summary>One recorded run of system actions in Settings.</summary>
public sealed record AgentRunRowViewModel(SystemActionRun Run, string Title, string Detail)
{
    public bool CanUndo => Run.UndoSteps.Count > 0;
    public string UndoName => Localizer.F("Undo the change made {0}", Title);

    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Title;
}

/// <summary>
/// Changes made by agents: every system action run (startup switches, junk, npm tools, WSL
/// disks) with when, who and why, and an Undo for those the tool can put back. A person always
/// sees what bots did on their PC.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<AgentRunRowViewModel> AgentRunRows { get; } = [];
    [ObservableProperty] private string _agentRunsStatus = "";

    /// <summary>Where runs are recorded; replaceable for tests.</summary>
    public SystemActionStore ActionStore { get; init; } = new(SystemActionStore.DefaultFolder);

    /// <summary>What undo changes; this PC by default, replaceable for tests.</summary>
    public ISystemActionHost ActionHost { get; init; } = new SystemActionHost();

    private void RefreshAgentRuns()
    {
        var runs = ActionStore.Runs();
        AgentRunRows.Clear();
        foreach (var r in runs.Take(50))
        {
            var title = Localizer.F("{0} by {1}", r.Utc.ToLocalTime().ToString("g"), r.By);
            var steps = string.Join("\n", r.Steps.Select(s => "• " + s.Step.Effect + (s.Status switch { StepStatus.Done => "", StepStatus.Skipped => " (" + Localizer.F("skipped: {0}", s.Detail) + ")", _ => " (" + Localizer.F("failed: {0}", s.Detail) + ")" })));
            AgentRunRows.Add(new AgentRunRowViewModel(r, title, (r.Reason.Length > 0 ? Localizer.F("Why: {0}", r.Reason) + "\n" : "") + steps));
        }
        AgentRunsStatus = runs.Count == 0
            ? Localizer.T("No agent has changed anything on this computer.")
            : Localizer.N(runs.Count, "{0} change was made through agents or the command line.", "{0} changes were made through agents or the command line.");
    }

    [RelayCommand]
    private async Task UndoAgentRunAsync(AgentRunRowViewModel? row)
    {
        if (row is null || !row.CanUndo) return;
        if (!_confirmation.Confirm(Localizer.T("Undo this change?"),
                string.Join("\n", row.Run.UndoSteps.Select(u => "• " + SystemActions.Code(u.Kind) + " " + u.Target))))
            return;

        var result = await SystemActions.UndoAsync(row.Run, ActionHost, ActionStore, Localizer.T("you, in Settings"));
        AppLog.Info($"Undo of system action run {row.Run.RunId}: {(result.Applied ? "done" : result.Refusal)}");
        RefreshAgentRuns();
        AgentRunsStatus = result.Applied
            ? Localizer.T("Put back. The undo is listed above as its own change.")
            : Localizer.F("Could not put it back: {0}", result.Refusal ?? "");
    }
}

/// <summary>
/// Pause agents, and what an agent is doing right now. Pausing turns every unattended permission
/// off for a day (agent plans, system actions, autopilot) without touching the settings the person
/// chose; agents can still look and plan. The "working now" line is read from the locks a change
/// holds while it runs, so it shows changes from any process: an agent, the command line, autopilot.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AgentsNotPaused))] private bool _agentsPaused;
    public bool AgentsNotPaused => !AgentsPaused;
    public bool IsAgentWorking => AgentWorkingNow.Length > 0;
    [ObservableProperty] private string _agentsPausedText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsAgentWorking))] private string _agentWorkingNow = "";
    private CancellationTokenSource? _agentWatch;

    /// <summary>
    /// A change another program is making. The window's own clean-ups and undos hold the same locks, so the
    /// locks themselves say when this process is the holder; that covers every button without counting each.
    /// </summary>
    private bool OthersApplying() =>
        (Executor.ApplyRunning() && !Executor.ApplyingInThisProcess) ||
        (ActionStore.ChangeRunning && !SystemActionStore.ChangingInThisProcess);

    private void RefreshAgentPause()
    {
        var until = AgentPause.Until(PolicyPath, DateTime.UtcNow);
        AgentsPaused = until is not null;
        AgentsPausedText = until is { } u
            ? Localizer.F("Agents are paused until {0}. They can still look and plan; nothing changes without you.", u.ToLocalTime().ToString("g"))
            : "";
        AgentWorkingNow = OthersApplying()
            ? Localizer.T("An agent or the command line is making a change right now. It will be listed here with Undo when it ends.")
            : "";
    }

    /// <summary>Checks every few seconds while the window is open, so the line appears and goes by itself.</summary>
    private void StartAgentWatch()
    {
        if (_agentWatch is not null) return;
        _agentWatch = new CancellationTokenSource();
        var ct = _agentWatch.Token;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
            var wasWorking = false;
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    var working = OthersApplying();
                    if (working == wasWorking)
                    {
                        // A pause that has run out: the line and Resume go by themselves.
                        if (AgentsPaused && AgentPause.Until(PolicyPath, DateTime.UtcNow) is null)
                            System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshAgentPause);
                        continue;
                    }
                    wasWorking = working;
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { RefreshAgentPause(); if (!working) RefreshAgentRuns(); });
                }
                catch (Exception ex) { AppLog.Warn("Agent watch: " + ex.Message); }
            }
        }, ct);
    }

    [RelayCommand]
    private void PauseAgents()
    {
        try { AgentPause.Pause(PolicyPath, DateTime.UtcNow.AddDays(1)); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { AgentRunsStatus = Localizer.F("Could not pause agents: {0}", ex.Message); return; }
        AppLog.Info("Agents paused from the window for a day.");
        RefreshAgentPause();
    }

    [RelayCommand]
    private void ResumeAgents()
    {
        AgentPause.Resume(PolicyPath);
        AppLog.Info("Agents resumed from the window.");
        RefreshAgentPause();
    }
}
