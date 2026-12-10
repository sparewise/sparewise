using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.Scanning;


/// <summary>
/// sparewise clear-projects FOLDER [--idle] [--days 180]: build and dependency folders of the projects under FOLDER
/// (only those of projects unchanged for --days with --idle), listed, then moved to the Recycle Bin only when the
/// person types yes. Each folder goes through the engine's project-build rule, which checks it again.
/// </summary>
internal static partial class Commands
{
    private static async Task<int> ClearProjects(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("clear-projects needs your projects folder, for example: clear-projects C:\\code --idle", 2);
        var root = Path.GetFullPath(args[1]);
        var idleOnly = args.Contains("--idle", StringComparer.OrdinalIgnoreCase);
        var days = int.TryParse(ValueAfter(args, "--days"), out var d) && d > 0 ? d : 180;
        var now = DateTime.UtcNow;

        var artifacts = (await new ProjectScanner().ScanAsync(root))
            .Where(a => !idleOnly || (a.ProjectLastChangedUtc is { } c && now - c > TimeSpan.FromDays(days)))
            .ToList();

        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.clear-projects/1");
                w.WriteString("folder", root);
                w.WriteBoolean("idleOnly", idleOnly);
                w.WriteNumber("bytes", artifacts.Sum(a => a.SizeBytes));
                w.WriteString("note", "Listing only. Clearing needs the person at the console: sparewise clear-projects FOLDER, then answer yes.");
                w.WriteStartArray("folders");
                foreach (var a in artifacts)
                {
                    w.WriteStartObject();
                    w.WriteString("path", a.ArtifactPath);
                    w.WriteString("kind", a.ArtifactKind);
                    w.WriteNumber("bytes", a.SizeBytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (artifacts.Count == 0) { Console.WriteLine(idleOnly ? CliText.F("No build folders in projects unchanged for {0} days.", days) : CliText.T("No build or dependency folders found.")); return 0; }
        foreach (var a in artifacts.Take(40))
            Console.WriteLine($"  {Size(a.SizeBytes),10}  {a.ArtifactPath}");
        if (artifacts.Count > 40) Console.WriteLine(CliText.F("  ... and {0} more", artifacts.Count - 40));
        Console.WriteLine(CliText.F("  {0,10}  in {1} folder(s). Each project rebuilds them with its own install or build.", Size(artifacts.Sum(a => a.SizeBytes)), artifacts.Count));
        if (Console.IsInputRedirected) { Console.WriteLine(CliText.T("Nothing was changed.")); return 0; }

        Console.Write(CliText.T("Move them to the Recycle Bin? Folders committed to git are never touched. Type yes to confirm: "));
        if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine(CliText.T("Nothing was changed.")); return 0; }

        var executor = new Executor(new UndoWindow(UndoWindow.DefaultRoot),
            (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Not a removal this command makes." },
            PlanStore.DefaultAuditPath, new Recycler(), rules: RemovalRules.Default);
        var steps = artifacts.Select(a => Removals.ProjectBuildAt(a.ArtifactPath, a.SizeBytes, $"{Path.GetFileName(a.ProjectPath)}\\{a.ArtifactKind}")).ToList();
        var outcome = executor.Apply(Removals.Plan(steps), Policy.Default, confirmedByPerson: true);
        var done = outcome.Steps.Where(s => s.Status == StepStatus.Done).ToList();
        Console.WriteLine(CliText.F("Moved {0} ({1} folders) to the Recycle Bin.", Size(done.Sum(s => s.Step.Bytes)), done.Count));
        foreach (var s in outcome.Steps.Where(s => s.Status != StepStatus.Done).Take(10))
            Console.WriteLine(CliText.F("  left: {0}: {1}", s.Step.Path, s.Detail));
        return done.Count == steps.Count ? 0 : 3;
    }
}
