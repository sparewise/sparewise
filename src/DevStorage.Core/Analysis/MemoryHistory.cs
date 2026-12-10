using System.Text.Json;

namespace DevStorage.Core.Analysis;

/// <summary>Memory per program at one moment.</summary>
public sealed record MemorySample(DateTime Utc, IReadOnlyDictionary<string, long> Programs);

/// <summary>A program whose memory kept climbing since it last started: restarting it gives the growth back.</summary>
public sealed record MemoryGrower(string Name, long FromBytes, long NowBytes, TimeSpan Over);

/// <summary>
/// A week of memory per program, one sample an hour, kept by the tray monitor. Only programs using
/// 100 MB or more are kept, and only names and sizes: nothing about what they hold. From it,
/// <see cref="Growers"/> finds programs that kept growing (a leak) rather than ones that are simply big.
/// </summary>
public static class MemoryHistory
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);
    public const long KeptFromBytes = 100L << 20;
    public const long GrowerFromBytes = 1L << 30;
    public static readonly TimeSpan GrowerOver = TimeSpan.FromHours(24);

    public static string DefaultFile => Path.Combine(AppPaths.DataDirectory, "memory-history.jsonl");

    /// <summary>
    /// Programs at 1 GB or more that at least doubled over a day or more of uninterrupted running and never
    /// shrank much on the way (so a program that is big by design, or freed memory, is not called a leak).
    /// A gap in the samples where the program was missing means it restarted, and the climb counts from there.
    /// </summary>
    public static IReadOnlyList<MemoryGrower> Growers(IReadOnlyList<MemorySample> samples)
    {
        var ordered = samples.OrderBy(s => s.Utc).ToList();
        if (ordered.Count < 3) return [];
        var latest = ordered[^1];
        var found = new List<MemoryGrower>();
        foreach (var (name, now) in latest.Programs)
        {
            if (now < GrowerFromBytes) continue;
            // The run of samples since the program was last missing (that is, since it last started).
            var run = new List<(DateTime Utc, long Bytes)>();
            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                if (!ordered[i].Programs.TryGetValue(name, out var b)) break;
                run.Insert(0, (ordered[i].Utc, b));
            }
            if (run.Count < 3 || latest.Utc - run[0].Utc < GrowerOver) continue;
            var start = run[0].Bytes;
            if (start * 2 > now) continue;
            var steady = run.Zip(run.Skip(1)).All(p => p.Second.Bytes >= p.First.Bytes * 0.85);
            if (steady) found.Add(new MemoryGrower(name, start, now, latest.Utc - run[0].Utc));
        }
        return found.OrderByDescending(g => g.NowBytes - g.FromBytes).ToList();
    }

    public static IReadOnlyList<MemorySample> Load(string? file = null)
    {
        file ??= DefaultFile;
        var list = new List<MemorySample>();
        try
        {
            if (!File.Exists(file)) return list;
            foreach (var line in OwnDataFile.ReadText(file).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var t = doc.RootElement.GetProperty("t").GetDateTime();
                    var programs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    foreach (var prop in doc.RootElement.GetProperty("p").EnumerateObject()) programs[prop.Name] = prop.Value.GetInt64();
                    list.Add(new MemorySample(DateTime.SpecifyKind(t, DateTimeKind.Utc), programs));
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Adds a sample unless one was taken within the hour; drops samples older than a week.</summary>
    public static bool Record(IEnumerable<(string Name, long Bytes)> processes, DateTime nowUtc, string? file = null)
    {
        file ??= DefaultFile;
        var kept = Load(file).Where(s => nowUtc - s.Utc < Keep).ToList();
        if (kept.Count > 0 && nowUtc - kept.Max(s => s.Utc) < Every - TimeSpan.FromMinutes(5)) return false;
        var programs = processes
            .Where(p => !string.IsNullOrEmpty(p.Name))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Bytes: g.Sum(p => p.Bytes)))
            .Where(p => p.Bytes >= KeptFromBytes)
            .ToDictionary(p => p.Key, p => p.Bytes, StringComparer.OrdinalIgnoreCase);
        kept.Add(new MemorySample(nowUtc, programs));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllLines(temp, kept.Select(Line));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Every running process's name and memory now.</summary>
    public static List<(string Name, long Bytes)> ReadProcesses()
    {
        var list = new List<(string, long)>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                try { list.Add((p.ProcessName, p.WorkingSet64)); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return list;
    }

    private static string Line(MemorySample s)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("t", s.Utc);
            w.WriteStartObject("p");
            foreach (var (name, bytes) in s.Programs) w.WriteNumber(name, bytes);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }
}
