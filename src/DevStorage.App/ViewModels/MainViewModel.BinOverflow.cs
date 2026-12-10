using System.IO;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Before anything goes to the Recycle Bin: when the bin of a drive would go over its maximum, Windows quietly and
/// permanently removes the oldest items already in it. The confirmation then says so, so nobody loses files they
/// deleted earlier without knowing.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The bin's maximum and current use when adding bytes would overflow it; replaceable for tests.</summary>
    public Func<string, long, (long MaxBytes, long UsedBytes)?> BinOverflow { get; init; } =
        DevStorage.Core.Cleanup.RecycleBinGuard.OverflowRisk;

    /// <summary>A paragraph for the confirmation, or "" when every drive's bin has room.</summary>
    public string BinOverflowNote(IEnumerable<(string Path, long Bytes)> items)
    {
        var notes = new List<string>();
        foreach (var drive in items.Where(i => i.Bytes > 0)
                     .GroupBy(i => Path.GetPathRoot(i.Path) ?? "", StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Key.Length > 0))
        {
            var adding = drive.Sum(i => i.Bytes);
            if (BinOverflow(drive.Key, adding) is not { } bin) continue;
            notes.Add(Localizer.F("The Recycle Bin on {0} holds up to {1} and already has {2}. Moving {3} there makes Windows permanently remove the oldest items already in it. If you may want them back, look in the bin first.",
                drive.Key.TrimEnd('\\'), LocationRowViewModel.FormatSize(bin.MaxBytes), LocationRowViewModel.FormatSize(bin.UsedBytes),
                LocationRowViewModel.FormatSize(adding)));
        }
        return notes.Count == 0 ? "" : "\n\n" + string.Join("\n", notes);
    }
}
