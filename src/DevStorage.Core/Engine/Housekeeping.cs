using DevStorage.Core.Cleanup;

namespace DevStorage.Core.Engine;

/// <summary>
/// The engine's own tidying: expired holds move on to the Recycle Bin and plans past their expiry are dropped.
/// It moves things, so it runs only alongside something that changes the disk anyway (apply, undo, free,
/// release, the tray's scheduled scan), never under a report, <c>held</c>, <c>status</c> or an MCP tool marked
/// read-only: a command that says it changes nothing must change nothing. Settling interrupted moves
/// (<see cref="UndoWindow.Recover"/>) is separate: it only corrects the tool's own records and may run anywhere.
/// </summary>
public static class Housekeeping
{
    /// <summary>Returns how many expired items went to the Recycle Bin.</summary>
    public static int Run(UndoWindow undo, PlanStore? plans = null, DateTime? nowUtc = null)
    {
        undo.Recover();
        var recycled = undo.Expire(nowUtc);
        (plans ?? new PlanStore(PlanStore.DefaultFolder)).RemoveExpired(nowUtc);
        return recycled;
    }
}
