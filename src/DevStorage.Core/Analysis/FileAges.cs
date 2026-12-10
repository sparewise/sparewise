namespace DevStorage.Core.Analysis;

/// <summary>How long ago files were last changed, in five spans.</summary>
public enum FileAge { UnderMonth, UnderSixMonths, UnderYear, UnderThreeYears, OverThreeYears }

public sealed record FileAgeTotal(FileAge Age, long Bytes, long Count);

public sealed record FileAgeBreakdown(string Root, IReadOnlyList<FileAgeTotal> Ages, long TotalBytes, long TotalCount);

/// <summary>
/// How much of a folder was changed recently and how much has sat untouched for years, like TreeSize's "age of
/// files". By the date a file was last changed, which Windows always keeps (last-read dates are often not kept).
/// From folder listings or the drive map's file index only: no file is opened.
/// </summary>
public static class FileAges
{
    public static FileAge Of(DateTime lastWriteUtc, DateTime nowUtc)
    {
        var age = nowUtc - lastWriteUtc;
        return age < TimeSpan.FromDays(30) ? FileAge.UnderMonth
            : age < TimeSpan.FromDays(182) ? FileAge.UnderSixMonths
            : age < TimeSpan.FromDays(365) ? FileAge.UnderYear
            : age < TimeSpan.FromDays(3 * 365) ? FileAge.UnderThreeYears
            : FileAge.OverThreeYears;
    }

    /// <summary>Adds up files by age, newest span first. Pure, for tests and for walks that already have the files.</summary>
    public static FileAgeBreakdown Summarise(string root, IEnumerable<FileFacts> files, DateTime nowUtc)
    {
        var bytes = new long[Enum.GetValues<FileAge>().Length];
        var counts = new long[bytes.Length];
        foreach (var f in files)
        {
            var a = (int)Of(f.LastWriteUtc, nowUtc);
            bytes[a] += f.Bytes;
            counts[a]++;
        }
        return new FileAgeBreakdown(root,
            Enum.GetValues<FileAge>().Select(a => new FileAgeTotal(a, bytes[(int)a], counts[(int)a])).ToList(),
            bytes.Sum(), counts.Sum());
    }

    public static Task<FileAgeBreakdown> BreakdownAsync(string root, DateTime nowUtc, IProgress<long>? filesRead = null, CancellationToken ct = default) =>
        Task.Run(() => Summarise(root, FileTypes.Counted(FileTypes.Walk(root, ct), filesRead), nowUtc), ct);

    public static Task<FileAgeBreakdown> BreakdownAsync(FileIndex index, string root, DateTime nowUtc, CancellationToken ct = default) =>
        Task.Run(() => Summarise(Path.GetFullPath(root), index.Under(root, ct), nowUtc), ct);
}
