using System.Buffers.Binary;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>
/// Videos that are copies of one another (re-encoded, resized, renamed), found without any video
/// decoder: two videos match when they last the same time (within 2 %) and the frame Windows
/// shows for each looks alike. When a duration cannot be read, only near-identical frames
/// match. Shown, never deleted: the person compares and decides.
/// </summary>
public static class SimilarVideos
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".3gp" };

    public const double DurationTolerance = 0.02;
    public const int MaxDistanceWithDuration = 6;
    public const int MaxDistanceWithoutDuration = 3;

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path));

    public static bool Alike((ulong Hash, double? Seconds) a, (ulong Hash, double? Seconds) b)
    {
        var distance = SimilarImages.Distance(a.Hash, b.Hash);
        if (a.Seconds is { } x && b.Seconds is { } y)
            return x > 0 && y > 0 && Math.Abs(x - y) <= DurationTolerance * Math.Max(x, y) && distance <= MaxDistanceWithDuration;
        return distance <= MaxDistanceWithoutDuration;
    }

    /// <summary>Groups alike videos, largest group first; each video in at most one group.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Group(IReadOnlyList<(string Path, ulong Hash, double? Seconds)> videos)
    {
        var parent = Enumerable.Range(0, videos.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        for (var i = 0; i < videos.Count; i++)
        for (var j = i + 1; j < videos.Count; j++)
            if (Alike((videos[i].Hash, videos[i].Seconds), (videos[j].Hash, videos[j].Seconds)))
                parent[Find(i)] = Find(j);

        return Enumerable.Range(0, videos.Count).GroupBy(Find).Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<string>)g.Select(i => videos[i].Path).Order(StringComparer.OrdinalIgnoreCase).ToList())
            .OrderByDescending(g => g.Count).ToList();
    }

    /// <summary>
    /// The length of an MP4, M4V or MOV video in seconds, from its movie header ('moov' → 'mvhd'),
    /// reading only box headers (the file is opened without changing its last-access time).
    /// Null for other formats or anything unexpected.
    /// </summary>
    public static double? Mp4Seconds(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".m4v" or ".mov" or ".3gp")) return null;
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(path);
            return Mp4Seconds(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static double? Mp4Seconds(Stream stream)
    {
        var moov = FindBox(stream, 0, stream.Length, "moov");
        if (moov is not { } m) return null;
        var mvhd = FindBox(stream, m.Start, m.End, "mvhd");
        if (mvhd is not { } h) return null;
        var head = new byte[32];
        stream.Position = h.Start;
        if (stream.Read(head, 0, head.Length) < 24) return null;
        // Version 0: 32-bit times; version 1: 64-bit.
        if (head[0] == 1)
        {
            var scale = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(20));
            var duration = BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(24));
            return scale == 0 ? null : (double)duration / scale;
        }
        else
        {
            var scale = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(12));
            var duration = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(16));
            return scale == 0 ? null : (double)duration / scale;
        }
    }

    /// <summary>The content range of the first box of a type between two offsets; follows box sizes only.</summary>
    private static (long Start, long End)? FindBox(Stream stream, long from, long to, string type)
    {
        var header = new byte[16];
        for (long at = from; at + 8 <= to;)
        {
            stream.Position = at;
            if (stream.Read(header, 0, 16) < 8) return null;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            int headerLength = 8;
            if (size == 1) { size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8)); headerLength = 16; }
            else if (size == 0) size = to - at;   // runs to the end
            if (size < headerLength || at + size > to + 8) return null;
            if (header[4] == type[0] && header[5] == type[1] && header[6] == type[2] && header[7] == type[3])
                return (at + headerLength, Math.Min(at + size, to));
            at += size;
        }
        return null;
    }
}
