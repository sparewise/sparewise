using System.Globalization;

namespace DevStorage.Core.Reporting;

/// <summary>One coloured arc of the drive ring, as SVG/WPF path data.</summary>
public sealed record RingArc(string Key, long Bytes, double Fraction, string PathData);

/// <summary>
/// The drive as a ring: each kind of use is an arc in proportion to its bytes,
/// and free space closes the circle. Pure geometry, so it is tested exactly;
/// the window only colours the arcs.
/// </summary>
public static class DriveRing
{
    /// <summary>
    /// Arcs for the given parts, clockwise from the top. Parts with no bytes are
    /// left out; anything over the drive's total is scaled down rather than
    /// drawing past a full circle.
    /// </summary>
    public static IReadOnlyList<RingArc> Layout(
        IReadOnlyList<(string Key, long Bytes)> parts, long totalBytes, double size, double thickness, double gapDegrees = 1.2)
    {
        var shown = parts.Where(p => p.Bytes > 0).ToList();
        var sum = shown.Sum(p => p.Bytes);
        var denominator = Math.Max(totalBytes, sum);
        if (denominator <= 0 || shown.Count == 0) return [];

        var radius = (size - thickness) / 2;
        var centre = size / 2;
        var arcs = new List<RingArc>(shown.Count);
        var angle = 0.0;

        foreach (var (key, bytes) in shown)
        {
            var fraction = (double)bytes / denominator;
            var sweep = fraction * 360;
            var drawn = Math.Max(0.01, sweep - (shown.Count > 1 ? gapDegrees : 0));
            arcs.Add(new RingArc(key, bytes, fraction, Arc(centre, radius, angle, Math.Min(drawn, 359.99))));
            angle += sweep;
        }

        return arcs;
    }

    /// <summary>Path data for an arc from <paramref name="startDegrees"/> (0 = top), clockwise.</summary>
    public static string Arc(double centre, double radius, double startDegrees, double sweepDegrees)
    {
        var (x1, y1) = Point(centre, radius, startDegrees);
        var (x2, y2) = Point(centre, radius, startDegrees + sweepDegrees);
        var large = sweepDegrees > 180 ? 1 : 0;
        return string.Create(CultureInfo.InvariantCulture,
            $"M {x1:0.###},{y1:0.###} A {radius:0.###},{radius:0.###} 0 {large} 1 {x2:0.###},{y2:0.###}");
    }

    private static (double X, double Y) Point(double centre, double radius, double degrees)
    {
        var radians = (degrees - 90) * Math.PI / 180;
        return (centre + radius * Math.Cos(radians), centre + radius * Math.Sin(radians));
    }
}
