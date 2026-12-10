namespace DevStorage.Core.Reporting;

/// <summary>
/// Some listed folders sit inside other listed ones (Chocolatey's cache is inside Temp). Each keeps its full size on
/// its own row, but a total must count those bytes once: the outer folder counts only what is not listed separately.
/// </summary>
public static class NestedSizes
{
    /// <summary>For each item, its size less the sizes of listed folders directly inside it, never below zero.</summary>
    public static long[] Exclusive(IReadOnlyList<(string Path, long Bytes)> items)
    {
        var sep = Path.DirectorySeparatorChar;
        var paths = items.Select(i => Normal(i.Path)).ToArray();
        var result = items.Select(i => i.Bytes).ToArray();

        for (var child = 0; child < items.Count; child++)
        {
            // The nearest listed folder that holds this one: only it gives up these bytes, so a folder three levels
            // in is not taken away twice.
            var parent = -1;
            for (var p = 0; p < items.Count; p++)
            {
                if (p == child || paths[p].Length >= paths[child].Length) continue;
                if (!paths[child].StartsWith(paths[p] + sep, StringComparison.OrdinalIgnoreCase)) continue;
                if (parent < 0 || paths[p].Length > paths[parent].Length) parent = p;
            }
            if (parent >= 0) result[parent] = Math.Max(0, result[parent] - items[child].Bytes);
        }
        return result;
    }

    private static string Normal(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path.TrimEnd(Path.DirectorySeparatorChar); }
    }
}
