namespace DevStorage.Core.Reporting;

/// <summary>One tile of the storage map.</summary>
public sealed record TreemapTile(string Id, long Weight, double X, double Y, double Width, double Height);

/// <summary>
/// Lays out the storage map: each item a rectangle whose area is its share of the
/// whole, filling the given box exactly. Squarified layout (Bruls, Huizing and
/// van Wijk, 2000) keeps tiles near square, so even small items stay readable and
/// clickable, which a plain slice-and-dice layout does not.
/// </summary>
public static class Treemap
{
    /// <summary>
    /// Tiles for <paramref name="items"/> inside a <paramref name="width"/> by
    /// <paramref name="height"/> box. Items of zero or negative weight get no tile.
    /// Largest first, so the biggest item is always at the top left.
    /// </summary>
    public static IReadOnlyList<TreemapTile> Layout(IEnumerable<(string Id, long Weight)> items, double width, double height)
    {
        var sorted = items.Where(i => i.Weight > 0).OrderByDescending(i => i.Weight).ToList();
        var tiles = new List<TreemapTile>(sorted.Count);
        if (sorted.Count == 0 || width <= 0 || height <= 0) return tiles;

        double total = sorted.Sum(i => (double)i.Weight);
        var scale = width * height / total;

        var x = 0.0; var y = 0.0; var w = width; var h = height;
        var row = new List<(string Id, long Weight, double Area)>();
        var index = 0;

        while (index < sorted.Count)
        {
            var next = (sorted[index].Id, sorted[index].Weight, Area: sorted[index].Weight * scale);
            var side = Math.Min(w, h);

            // Keep adding to the row while that makes its worst tile more square.
            if (row.Count == 0 || Worst(row, next.Area, side) <= Worst(row, 0, side))
            {
                row.Add(next);
                index++;
                continue;
            }

            (x, y, w, h) = PlaceRow(row, x, y, w, h, tiles);
            row.Clear();
        }

        if (row.Count > 0) PlaceRow(row, x, y, w, h, tiles);
        return tiles;
    }

    /// <summary>The worst aspect ratio in a row laid along a side of the given length.</summary>
    private static double Worst(List<(string Id, long Weight, double Area)> row, double extra, double side)
    {
        var areas = row.Select(r => r.Area).Append(extra).Where(a => a > 0).ToList();
        var sum = areas.Sum();
        var max = areas.Max();
        var min = areas.Min();
        var s2 = side * side;
        return Math.Max(s2 * max / (sum * sum), sum * sum / (s2 * min));
    }

    /// <summary>Places a row along the shorter side and returns the box left over.</summary>
    private static (double X, double Y, double W, double H) PlaceRow(
        List<(string Id, long Weight, double Area)> row, double x, double y, double w, double h, List<TreemapTile> tiles)
    {
        var sum = row.Sum(r => r.Area);

        if (w >= h)
        {
            // A column on the left, as wide as the row's area needs.
            var columnWidth = sum / h;
            var cy = y;
            for (var i = 0; i < row.Count; i++)
            {
                // The last tile takes what is left, so rounding never leaves a gap.
                var tileHeight = i == row.Count - 1 ? y + h - cy : row[i].Area / columnWidth;
                tiles.Add(new TreemapTile(row[i].Id, row[i].Weight, x, cy, columnWidth, tileHeight));
                cy += tileHeight;
            }
            return (x + columnWidth, y, Math.Max(0, w - columnWidth), h);
        }
        else
        {
            // A band across the top.
            var bandHeight = sum / w;
            var cx = x;
            for (var i = 0; i < row.Count; i++)
            {
                var tileWidth = i == row.Count - 1 ? x + w - cx : row[i].Area / bandHeight;
                tiles.Add(new TreemapTile(row[i].Id, row[i].Weight, cx, y, tileWidth, bandHeight));
                cx += tileWidth;
            }
            return (x, y + bandHeight, w, Math.Max(0, h - bandHeight));
        }
    }
}
