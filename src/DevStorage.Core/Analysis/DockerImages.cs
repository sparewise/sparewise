using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace DevStorage.Core.Analysis;

/// <summary>One Docker image with what uses it.</summary>
public sealed record DockerImage(string Name, string Id, long Bytes, DateTime? CreatedUtc, int Containers, bool Running, DateTime? LastUsedUtc)
{
    /// <summary>No container of any state was made from it, so nothing on this PC depends on it.</summary>
    public bool Unused => Containers == 0;

    /// <summary>Docker's own command for it. Removing an image a container needs is refused by Docker itself.</summary>
    public string RemoveCommand => $"docker image rm {(Name.Contains("<none>") ? Id[..Math.Min(Id.Length, 19)] : Name)}";
}

/// <summary>
/// Docker's own totals say how much is reclaimable, not which images. This lists every image with the containers
/// made from it: the newest such container is when the image was last used, and an image no container was made from
/// is used by nothing on this PC. Report only; removing goes through Docker, which keeps any image still in use.
/// </summary>
public static class DockerImages
{
    public static IReadOnlyList<DockerImage>? List()
    {
        var images = Run(["image", "ls", "--no-trunc", "--format", "{{json .}}"]);
        if (images is null) return null;
        var containers = Run(["ps", "-a", "--no-trunc", "--format", "{{json .}}"]) ?? "";
        return Combine(images, containers);
    }

    /// <summary>"docker image ls" and "docker ps -a" JSON lines, matched by image name or id. Pure, for tests.</summary>
    internal static IReadOnlyList<DockerImage> Combine(string imageLines, string containerLines)
    {
        var used = new List<(string Image, DateTime? Created, bool Running)>();
        foreach (var r in Lines(containerLines))
            used.Add((Str(r, "Image"), Time(Str(r, "CreatedAt")), Str(r, "State").Equals("running", StringComparison.OrdinalIgnoreCase)));

        var list = new List<DockerImage>();
        foreach (var r in Lines(imageLines))
        {
            var repo = Str(r, "Repository");
            var tag = Str(r, "Tag");
            var id = Str(r, "ID");
            var name = $"{repo}:{tag}";
            var shortId = id.StartsWith("sha256:", StringComparison.Ordinal) ? id[7..] : id;
            bool Mine((string Image, DateTime?, bool) c) =>
                c.Image == name || (tag == "latest" && c.Image == repo) ||
                (shortId.Length >= 12 && (c.Image.StartsWith(shortId[..12], StringComparison.OrdinalIgnoreCase) || c.Image.Contains(shortId, StringComparison.OrdinalIgnoreCase)));
            var mine = used.Where(Mine).ToList();
            list.Add(new DockerImage(name, id, DockerReclaimable.ParseSize(Str(r, "Size")), Time(Str(r, "CreatedAt")),
                mine.Count, mine.Any(c => c.Running), mine.Max(c => c.Created)));
        }
        return list.OrderByDescending(i => i.Unused).ThenByDescending(i => i.Bytes).ToList();
    }

    private static IEnumerable<JsonElement> Lines(string text)
    {
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            JsonElement root;
            try { using var doc = JsonDocument.Parse(line); root = doc.RootElement.Clone(); }
            catch (JsonException) { continue; }
            yield return root;
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Docker prints "2026-09-12 10:31:07 +0200 CEST"; the zone name at the end is dropped.</summary>
    internal static DateTime? Time(string text)
    {
        var parts = text.Split(' ');
        if (parts.Length < 3) return null;
        return DateTimeOffset.TryParseExact($"{parts[0]} {parts[1]} {parts[2]}", "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var at) ? at.UtcDateTime : null;
    }

    private static string? Run(string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("docker") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var process = Process.Start(start);
            if (process is null) return null;
            _ = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(60_000)) { process.Kill(); return null; }
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
