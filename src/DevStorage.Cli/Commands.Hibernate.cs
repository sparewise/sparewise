using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;


/// <summary>
/// sparewise hibernate PROJECT [--to FOLDER]: packs a project you are not working on into one verified archive,
/// without what rebuilds by itself, then (only with a person at the console) moves the original to the Recycle Bin.
/// sparewise restore-project ARCHIVE [--to FOLDER]: unpacks it where it was and names the rebuild command.
/// </summary>
internal static partial class Commands
{
    private static string DefaultHibernationFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Sparewise hibernated projects");

    private static int Hibernate(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("hibernate needs a project folder, for example: hibernate C:\\code\\old-app", 2);
        var project = Path.GetFullPath(args[1]);
        var folder = ValueAfter(args, "--to") ?? DefaultHibernationFolder;

        var result = ProjectHibernation.Hibernate(project, folder);
        if (result.Error is { } error) return Fail(error, 3);

        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.hibernate/1");
                w.WriteString("project", project);
                w.WriteString("archive", result.Archive);
                w.WriteNumber("archiveBytes", result.ArchiveBytes);
                w.WriteNumber("projectBytes", result.ProjectBytes);
                w.WriteNumber("files", result.Files);
                w.WriteNumber("leftOutFolders", result.LeftOut.Count);
                w.WriteBoolean("verified", true);
                w.WriteString("note", "The project is unchanged. Removing it needs the person at the console: sparewise hibernate PROJECT, then answer yes.");
                w.WriteEndObject();
            });

        Console.WriteLine(CliText.F("Packed {0} files ({1}) into {2} ({3}).", result.Files, Size(result.ProjectBytes), result.Archive, Size(result.ArchiveBytes)));
        if (result.LeftOut.Count > 0)
            Console.WriteLine(CliText.F("Left out {0} folder(s) that rebuild by themselves, such as {1}.", result.LeftOut.Count, Path.GetFileName(result.LeftOut[0])));
        Console.WriteLine(CliText.T("Checked: every file is in the archive with the same size and content."));
        if (Console.IsInputRedirected) { Console.WriteLine(CliText.T("The project is unchanged.")); return 0; }

        Console.Write(CliText.F("Move {0} to the Recycle Bin now? The archive stays. Type yes to confirm: ", project));
        if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(CliText.T("The project is unchanged."));
            return 0;
        }

        var executor = new Executor(new UndoWindow(UndoWindow.DefaultRoot),
            (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Not a removal this command makes." },
            PlanStore.DefaultAuditPath, new Recycler(), rules: RemovalRules.Default);
        var size = new DevStorage.Core.Scanning.DirectorySizer().MeasureAsync(project).GetAwaiter().GetResult().SizeBytes;
        var outcome = executor.Apply(Removals.Plan([Removals.HibernatedOriginalAt(project, result.Archive, size)]), Policy.Default, confirmedByPerson: true);
        var step = outcome.Steps.FirstOrDefault();
        if (step?.Status == StepStatus.Done)
        {
            Console.WriteLine(CliText.F("Moved {0} to the Recycle Bin. Bring it back any time: sparewise restore-project \"{1}\"", project, result.Archive));
            return 0;
        }
        Console.WriteLine(CliText.F("The project stayed where it is: {0}", step?.Detail));
        return 3;
    }

    private static int RestoreProject(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("restore-project needs an archive made by hibernate", 2);
        var (folder, rebuild, error) = ProjectHibernation.Restore(Path.GetFullPath(args[1]), ValueAfter(args, "--to"));
        if (error is not null) return Fail(error, 3);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.restore-project/1");
                w.WriteString("folder", folder);
                w.WriteStartArray("rebuildWith");
                foreach (var r in rebuild) w.WriteStringValue(r);
                w.WriteEndArray();
                w.WriteEndObject();
            });
        Console.WriteLine(CliText.F("Restored to {0}. The archive stays until you remove it.", folder));
        if (rebuild.Count > 0) Console.WriteLine(CliText.T("To bring back what was left out, run there: ") + string.Join("; ", rebuild));
        return 0;
    }
}
