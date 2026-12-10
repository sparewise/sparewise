using System.Text;
using System.Text.Json;
using DevStorage.Core.Analysis;


/// <summary>
/// sparewise models share [--apply] | sparewise models unshare [RUN|all]: identical model weights kept by two tools,
/// stored once with a hard link. Listing is read-only; linking and undoing need a person at the console.
/// </summary>
internal static partial class Commands
{
    private static int ModelsCommand(string[] args, bool json) =>
        args.Length > 1 && args[1].Equals("share", StringComparison.OrdinalIgnoreCase) ? ShareModels(args, json)
        : args.Length > 1 && args[1].Equals("unshare", StringComparison.OrdinalIgnoreCase) ? UnshareModels(args, json)
        : Models(json);

    private static int ShareModels(string[] args, bool json)
    {
        var copies = ModelSharing.Find();
        var apply = args.Contains("--apply", StringComparer.OrdinalIgnoreCase);

        if (!apply)
        {
            if (json)
                return Json(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("schema", "devstorage.model-share/1");
                    w.WriteNumber("savableBytes", copies.Sum(c => c.Bytes));
                    w.WriteString("note", "Identical by SHA-256. Sharing keeps both files where each tool expects them and stores the bytes once (NTFS hard link); undo copies them back. Applying needs the person at the console: sparewise models share --apply.");
                    w.WriteStartArray("copies");
                    foreach (var c in copies)
                    {
                        w.WriteStartObject();
                        w.WriteString("keep", $"{c.KeepTool}: {c.KeepModel}");
                        w.WriteString("keepPath", c.KeepPath);
                        w.WriteString("share", $"{c.LinkTool}: {c.LinkModel}");
                        w.WriteString("sharePath", c.LinkPath);
                        w.WriteNumber("bytes", c.Bytes);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                });
            if (copies.Count == 0) { Console.WriteLine(CliText.T("No model is stored twice by two tools on the same drive.")); return 0; }
            foreach (var c in copies)
                Console.WriteLine(CliText.F("  {0,10}  {1}: {2}  is the same file as  {3}: {4}", Size(c.Bytes), c.LinkTool, c.LinkModel, c.KeepTool, c.KeepModel));
            Console.WriteLine(CliText.F("  {0,10}  could be stored once. Both tools keep working; undo copies the files back.", Size(copies.Sum(c => c.Bytes))));
            Console.WriteLine(CliText.T("  To do it:  sparewise models share --apply"));
            return 0;
        }

        if (Console.IsInputRedirected || json)
            return Fail("sharing model files changes them on disk, so a person at the console confirms it: sparewise models share --apply", 3);
        if (copies.Count == 0) { Console.WriteLine(CliText.T("Nothing to share.")); return 0; }

        Console.WriteLine(CliText.T("Each file below becomes a second name for the identical file the other tool keeps (an NTFS hard link)."));
        Console.WriteLine(CliText.T("Both are checked again byte for byte first; a model open in a running program is skipped."));
        foreach (var c in copies) Console.WriteLine($"  {Size(c.Bytes),10}  {c.LinkPath}");
        Console.WriteLine(CliText.T("Undo any time with:  sparewise models unshare all"));
        Console.Write(CliText.T("Type yes to go ahead, anything else to cancel: "));
        if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine(CliText.T("Cancelled. Nothing changed.")); return 1; }

        var runId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        long saved = 0;
        foreach (var c in copies)
        {
            var problem = ModelSharing.Share(c, runId);
            if (problem is null) { saved += c.Bytes; Console.WriteLine(CliText.F("  shared   {0}: {1}", c.LinkTool, c.LinkModel)); }
            else Console.WriteLine(CliText.F("  skipped  {0}: {1} ({2})", c.LinkTool, c.LinkModel, problem));
        }
        Console.WriteLine(CliText.F("Done: {0} stored once instead of twice. Undo: sparewise models unshare {1}", Size(saved), runId));
        return 0;
    }

    private static int UnshareModels(string[] args, bool json)
    {
        if (Console.IsInputRedirected || json)
            return Fail("giving shared model files their own copies again needs a person at the console.", 3);
        var which = args.Length > 2 ? args[2] : "all";
        var links = ModelSharing.ReadLog().Where(l => which == "all" || l.RunId == which).ToList();
        if (links.Count == 0) { Console.WriteLine(CliText.T("No shared model files recorded.")); return 0; }
        foreach (var l in links)
        {
            var problem = ModelSharing.Unshare(l);
            Console.WriteLine(problem is null ? CliText.F("  separate again  {0}", l.LinkPath) : CliText.F("  left as it is   {0} ({1})", l.LinkPath, problem));
        }
        return 0;
    }
}
