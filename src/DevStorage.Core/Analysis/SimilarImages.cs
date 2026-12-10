using System.Numerics;

namespace DevStorage.Core.Analysis;

/// <summary>
/// Photos that look alike (burst shots, edits, resized copies), like Czkawka or
/// CleanMyMac Photos find. No AI model: each picture gets a 64-bit fingerprint
/// (a "difference hash": the picture shrunk to 9×8 grey dots, each bit saying
/// whether a dot is brighter than the one to its right). Pictures whose
/// fingerprints differ in only a few bits look alike to a person.
///
/// Shown, never deleted: the person compares and decides. "Looks alike" is a
/// suggestion, unlike exact duplicates, which are proven byte for byte.
/// </summary>
public static class SimilarImages
{
    /// <summary>At most this many differing bits counts as alike. Small enough to keep different photos apart.</summary>
    public const int DefaultMaxDistance = 6;

    /// <summary>Fingerprint from 72 grey values, 9 wide and 8 tall, row by row.</summary>
    public static ulong DifferenceHash(ReadOnlySpan<byte> gray9x8)
    {
        if (gray9x8.Length != 72) throw new ArgumentException("Need 9×8 grey values.", nameof(gray9x8));
        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 8; x++)
        {
            if (gray9x8[y * 9 + x] > gray9x8[y * 9 + x + 1]) hash |= 1UL << bit;
            bit++;
        }
        return hash;
    }

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>
    /// Groups pictures that look alike, largest group first. Each group holds at
    /// least two pictures; a picture is in at most one group.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Group(
        IReadOnlyList<(string Path, ulong Hash)> pictures, int maxDistance = DefaultMaxDistance)
    {
        var parent = Enumerable.Range(0, pictures.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);

        for (var i = 0; i < pictures.Count; i++)
        for (var j = i + 1; j < pictures.Count; j++)
            if (Distance(pictures[i].Hash, pictures[j].Hash) <= maxDistance)
                parent[Find(i)] = Find(j);

        return Enumerable.Range(0, pictures.Count)
            .GroupBy(Find)
            .Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<string>)g.Select(i => pictures[i].Path).Order(StringComparer.OrdinalIgnoreCase).ToList())
            .OrderByDescending(g => g.Count)
            .ToList();
    }
}
