using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
var resolver = new PathResolver();
var rows = KnownLocations.Windows.Select(l =>
{
    var resolved = resolver.Resolve(l.PathTemplate);
    var v = resolved is null ? null : CleanupSafety.Evaluate(l, resolved);
    return new
    {
        l.Id, l.DisplayName, Category = l.Category.ToString(), l.PathTemplate, l.CleanupCommand, l.RegeneratesAutomatically,
        Offered = v?.CanDelete ?? l.RegeneratesAutomatically,
        Reason = v?.Reason,
        Plain = PlainLanguage.For(l.Id),
        SelfCleaning = SelfCleaningTable.For(l.Id)?.Detail
    };
}).ToList();
File.WriteAllText(args[0], JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(rows.Count + " locations, offered " + rows.Count(r => r.Offered));
