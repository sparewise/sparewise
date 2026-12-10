using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>Plan → approve: a plan an agent made waits on Home until a person approves or dismisses it.</summary>
public sealed class PendingPlansTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pending-plans-").FullName;
    private string Plans => Path.Combine(_dir, "plans");
    private string Audit => Path.Combine(_dir, "audit.jsonl");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private Plan Save(DateTime expires)
    {
        var plan = new Plan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedUtc = DateTime.UtcNow,
            ExpiresUtc = expires,
            TargetBytes = 1000,
            Steps = [new PlanStep { ItemId = "npm-cache", Name = "npm cache", Path = @"C:\nowhere\npm-cache", Bytes = 1000, Action = ActionKind.Hold, Reason = "test" }]
        };
        new PlanStore(Plans).Save(plan);
        return plan;
    }

    [Fact]
    public void Only_plans_not_applied_and_not_expired_are_offered()
    {
        var waiting = Save(DateTime.UtcNow.AddHours(1));
        var applied = Save(DateTime.UtcNow.AddHours(1));
        Save(DateTime.UtcNow.AddHours(-1));   // expired
        File.WriteAllText(Audit, $"{{\"runId\":\"r1\",\"planId\":\"{applied.Id}\"}}\n");

        var list = PendingPlans.List(Plans, Audit, DateTime.UtcNow);

        Assert.Equal([waiting.Id], list.Select(p => p.Id));
    }

    [Fact]
    public void Autopilots_own_checks_are_never_offered_for_approval()
    {
        var plan = Save(DateTime.UtcNow.AddHours(1));
        new PlanStore(Plans).Save(plan with { Source = "autopilot" });
        Assert.Empty(PendingPlans.List(Plans, Audit, DateTime.UtcNow));
        Assert.Equal("autopilot", new PlanStore(Plans).Load(plan.Id)!.Source);
    }

    [Fact]
    public void Only_an_agents_plans_are_offered_and_a_persons_own_are_not()
    {
        var agents = Save(DateTime.UtcNow.AddHours(1));
        new PlanStore(Plans).Save(agents with { Source = PlanSources.Agent });
        var persons = Save(DateTime.UtcNow.AddHours(1));
        new PlanStore(Plans).Save(persons with { Source = PlanSources.Person });
        var older = Save(DateTime.UtcNow.AddHours(1));   // saved before sources were recorded

        var offered = PendingPlans.List(Plans, Audit, DateTime.UtcNow).Select(p => p.Id).ToHashSet();

        Assert.Equal(new HashSet<string> { agents.Id, older.Id }, offered);
    }

    [Fact]
    public void Dismiss_drops_the_plan_only()
    {
        var plan = Save(DateTime.UtcNow.AddHours(1));
        PendingPlans.Dismiss(Plans, plan.Id);
        Assert.Empty(PendingPlans.List(Plans, Audit, DateTime.UtcNow));
        PendingPlans.Dismiss(Plans, @"..\..\something");   // not a plan id: ignored
    }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public int Asked;
        public bool Confirm(string title, string message) { Asked++; return yes; }
    }

    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private (MainViewModel Vm, List<string> Applied) Build(bool confirm, Answer answer)
    {
        var applied = new List<string>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: answer)
        {
            PendingPlanFolder = Plans,
            PendingAuditPath = Audit,
            ApplyApprovedPlan = p => { applied.Add(p.Id); return new ApplyOutcome { Applied = true, RunId = "r", Refusal = null, Steps = [] }; }
        };
        return (vm, applied);
    }

    [Fact]
    public async Task Approve_asks_once_then_applies()
    {
        var plan = Save(DateTime.UtcNow.AddHours(1));
        var answer = new Answer(true);
        var (vm, applied) = Build(true, answer);
        vm.RefreshPendingPlans();
        Assert.True(vm.HasPendingPlans);

        await vm.ApprovePlanCommand.ExecuteAsync(vm.PendingPlanRows[0]);

        Assert.Equal(1, answer.Asked);
        Assert.Equal([plan.Id], applied);
    }

    [Fact]
    public async Task Saying_no_changes_nothing()
    {
        Save(DateTime.UtcNow.AddHours(1));
        var (vm, applied) = Build(false, new Answer(false));
        vm.RefreshPendingPlans();

        await vm.ApprovePlanCommand.ExecuteAsync(vm.PendingPlanRows[0]);

        Assert.Empty(applied);
        Assert.True(vm.HasPendingPlans);
    }

    [Fact]
    public async Task Approving_a_shrink_plan_says_what_it_saved_and_the_card_promises_only_that()
    {
        var plan = new Plan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedUtc = DateTime.UtcNow,
            ExpiresUtc = DateTime.UtcNow.AddHours(1),
            TargetBytes = 0,
            Steps = [new PlanStep { ItemId = "cold", Name = "old project", Path = @"C:\nowhere\old", Bytes = 10L << 30, FreesNowBytes = 3L << 30, Action = ActionKind.Compress, Reason = "test" }]
        };
        new PlanStore(Plans).Save(plan);
        var saved = 2L << 30;
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(true))
        {
            PendingPlanFolder = Plans,
            PendingAuditPath = Audit,
            ApplyApprovedPlan = p => new ApplyOutcome
            {
                Applied = true, RunId = "r", Refusal = null,
                Steps = [new StepOutcome(p.Steps[0], StepStatus.Done, null, null) { SavedBytes = saved }]
            }
        };
        vm.RefreshPendingPlans();
        Assert.Contains(LocationRowViewModel.FormatSize(3L << 30), vm.PendingPlanRows[0].Title);   // the estimate, not the 10 GB folder

        await vm.ApprovePlanCommand.ExecuteAsync(vm.PendingPlanRows[0]);

        Assert.Contains(LocationRowViewModel.FormatSize(saved), vm.PendingPlansStatus);   // not "0 B"
    }

    [Fact]
    public async Task A_plan_made_seconds_after_the_last_look_shows_on_the_next_switch_back()
    {
        var (vm, _) = Build(true, new Answer(true));
        await vm.RefreshPendingPlansAsync();
        Assert.False(vm.HasPendingPlans);

        Save(DateTime.UtcNow.AddHours(1));   // an agent plans while the person is in its chat
        await vm.RefreshPendingPlansAsync();

        Assert.True(vm.HasPendingPlans);
    }

    [Fact]
    public void The_same_plan_made_twice_shows_as_one_card()
    {
        Save(DateTime.UtcNow.AddHours(1));
        Save(DateTime.UtcNow.AddHours(1));   // an agent planning the same thing again on its next turn
        var (vm, _) = Build(true, new Answer(true));

        vm.RefreshPendingPlans();

        Assert.Single(vm.PendingPlanRows);
    }

    [Fact]
    public void Dismiss_in_the_window_hides_the_card()
    {
        Save(DateTime.UtcNow.AddHours(1));
        var (vm, applied) = Build(true, new Answer(true));
        vm.RefreshPendingPlans();

        vm.DismissPlanCommand.Execute(vm.PendingPlanRows[0]);

        Assert.False(vm.HasPendingPlans);
        Assert.Empty(applied);
    }
}
