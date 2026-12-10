using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Scanning;
using DevStorage.Data;

/// <summary>
/// "Free 20 GB" as one request: scan, plan with the engine's planner (safety rules, excluded
/// folders, lasting savings first, as little as possible), then the same apply path as `apply`:
/// a person at a console confirms; an agent's request runs only if the policy allows it. The
/// result is measured and says whether the goal was reached. Nothing here decides safety itself.
/// </summary>
internal static partial class Commands
{
    private static async Task<int> FreeGoalAsync(string[] args, bool json, UndoWindow undo)
    {
        if (args.Length < 2 || ParseSize(args[1]) is not { } goal || goal <= 0)
            return Fail("free needs a size, for example: free 20GB", 2);

        var locations = CompositeLocationProvider.Default.GetLocations();
        var results = await new KnownLocationScanner(locations).ScanAsync();
        IReadOnlyDictionary<string, RegrowthEstimate>? regrowth = null;
        try { regrowth = RegrowthAnalyzer.Analyse(await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { }

        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
        var items = ItemBuilder.Build(results, locations, regrowth, LastAccessTracking.Detect());
        var plan = Planner.FreeBytes(items, goal, UndoWindow.DefaultRoot, policy, unusedParts: DevStorage.Core.Analysis.CacheStaleness.MeasureKnown(LastAccessTracking.Detect(), DateTime.UtcNow));

        if (plan.Steps.Count == 0)
        {
            if (json) return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.apply/1");
                w.WriteBoolean("applied", false);
                w.WriteNumber("goalBytes", goal);
                w.WriteString("verification", "Nothing found rebuilds by itself right now. The space is in your own files and apps, which this tool does not remove; see storage_overview.");
                w.WriteEndObject();
            });
            Console.WriteLine(CliText.T("Nothing found rebuilds by itself right now. The space is in your own files and apps; see: overview"));
            return 0;
        }

        new PlanStore(PlanStore.DefaultFolder).Save(plan with { Source = AskedPlanSource() });
        if (!json && plan.PlannedBytes < goal)
            Console.WriteLine(CliText.F("Only {0} of the {1} asked for rebuilds by itself; the rest is your own files and apps.", Size(plan.PlannedBytes), Size(goal)));

        // The same path as `apply <plan>`: confirmation or policy, re-checked steps, audit, verification.
        return Apply(["apply", plan.Id], json, undo);
    }
}
