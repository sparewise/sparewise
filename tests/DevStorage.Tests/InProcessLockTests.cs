using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// The window's "an agent is making a change" line: the engine's locks say when this process itself holds
/// them, so the window's own clean-ups and undos are never shown as an agent's work. Only "true while held"
/// is checked: other tests running at the same time may hold the same locks in this process.
/// </summary>
public sealed class InProcessLockTests
{
    private sealed class FakeRecycler : IRecycler
    {
        public bool TryRecycle(string path) { Directory.Delete(path, true); return true; }
    }

    private static readonly CleanupVerdict Allowed = new() { Eligibility = CleanupEligibility.Eligible, Reason = "ok" };

    [Fact]
    public void The_engine_knows_while_this_process_holds_its_lock()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("npm"); s.CreateFile("npm/data.bin", 1000);
        var executor = new Executor(new UndoWindow(Path.Combine(s.Root, "undo"), new FakeRecycler()), (_, _) => Allowed, Path.Combine(s.Root, "audit.jsonl"), new FakeRecycler());
        var plan = new Plan
        {
            Id = Guid.NewGuid().ToString("N"), CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddHours(1), TargetBytes = 1000,
            Steps = [new PlanStep { ItemId = "npm", Name = "npm cache", Path = cache, Bytes = 1000, Action = ActionKind.Hold, Reason = "rebuilds" }]
        };
        bool? during = null;
        executor.Progress = (_, _, _) => during = Executor.ApplyingInThisProcess;

        var outcome = executor.Apply(plan, Policy.Default, confirmedByPerson: true);

        Assert.True(outcome.Applied);
        Assert.True(during);
    }

    [Fact]
    public void A_system_action_lock_this_process_holds_is_known_as_its_own_and_released_once()
    {
        using var box = new SandboxDirectory();
        var store = new SystemActionStore(box.Root);

        var held = store.TryLock();
        Assert.NotNull(held);
        Assert.True(store.ChangeRunning);
        Assert.True(SystemActionStore.ChangingInThisProcess);
        Assert.Null(store.TryLock());   // one change at a time, as before

        held!.Dispose();
        held.Dispose();   // a second release changes nothing
        Assert.False(store.ChangeRunning);
        using var again = store.TryLock();
        Assert.NotNull(again);
    }
}
