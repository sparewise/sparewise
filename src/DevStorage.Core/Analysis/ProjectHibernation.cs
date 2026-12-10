using System.IO.Compression;
using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public sealed record HibernateResult(string Archive, long ArchiveBytes, long ProjectBytes, int Files, IReadOnlyList<string> LeftOut, string? Error);

/// <summary>
/// Puts a project you are not working on into one archive: everything except what rebuilds by itself
/// (node_modules, virtual environments, target, bin/obj and the other build folders the project scan knows), with
/// the source, lockfiles and the whole git history kept. The archive is checked file by file (size and CRC-32)
/// against the project before anything else may happen; removing the original is a separate step, to the Recycle
/// Bin, through the engine, which checks the archive again. Restoring unpacks it where the project was and names the
/// command that rebuilds what was left out. Files are read without changing their last-read dates.
/// </summary>
public static class ProjectHibernation
{
    public const string ManifestName = ".sparewise-hibernation.json";

    /// <summary>The project's files, without folders that rebuild by themselves; also those folders.</summary>
    public static (List<string> Files, List<string> LeftOut) Contents(string project)
    {
        var files = new List<string>();
        var leftOut = new List<string>();
        var pending = new Stack<string>();
        pending.Push(project);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories())
            {
                if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) { leftOut.Add(sub.FullName); continue; }
                if (ProjectScanner.IsArtifact(sub.FullName, dir)) leftOut.Add(sub.FullName);
                else pending.Push(sub.FullName);
            }
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
                if ((file.Attributes & FileAttributes.ReparsePoint) == 0) files.Add(file.FullName);
        }
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return (files, leftOut);
    }

    /// <summary>Packs the project into archiveFolder\name-yyyyMMdd.zip and verifies it. The project is not changed.</summary>
    public static HibernateResult Hibernate(string project, string archiveFolder, DateTime? nowUtc = null)
    {
        project = Path.GetFullPath(project).TrimEnd('\\', '/');
        if (!Directory.Exists(project)) return Fail("The project folder is not there.");
        var full = Path.GetFullPath(archiveFolder).TrimEnd('\\', '/');
        if ((full + Path.DirectorySeparatorChar).StartsWith(project + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return Fail("The archive cannot be kept inside the project itself.");

        var (files, leftOut) = Contents(project);
        Directory.CreateDirectory(full);
        var archive = Path.Combine(full, $"{Path.GetFileName(project)}-{(nowUtc ?? DateTime.UtcNow):yyyyMMdd-HHmmss}.zip");
        long bytes = 0;
        try
        {
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                foreach (var file in files)
                {
                    var entry = zip.CreateEntry(Path.GetRelativePath(project, file).Replace('\\', '/'), CompressionLevel.Optimal);
                    var info = new FileInfo(file);
                    entry.LastWriteTime = info.LastWriteTime;
                    using var source = AccessTimePreservingFile.OpenRead(file);
                    using var target = entry.Open();
                    source.CopyTo(target);
                    bytes += info.Length;
                }
                var manifest = zip.CreateEntry(ManifestName);
                using var manifestStream = manifest.Open();
                using var m = new Utf8JsonWriter(manifestStream);
                m.WriteStartObject();
                m.WriteString("originalPath", project);
                m.WriteNumber("files", files.Count);
                m.WriteNumber("bytes", bytes);
                m.WriteStartArray("leftOut");
                foreach (var l in leftOut) m.WriteStringValue(Path.GetRelativePath(project, l));
                m.WriteEndArray();
                m.WriteStartArray("rebuildWith");
                foreach (var c in RebuildCommands(project)) m.WriteStringValue(c);
                m.WriteEndArray();
                m.WriteEndObject();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(archive);
            return Fail($"The archive could not be written: {ex.Message}");
        }

        if (Verify(archive, project) is { } problem)
        {
            TryDelete(archive);
            return Fail(problem);
        }
        return new HibernateResult(archive, new FileInfo(archive).Length, bytes, files.Count, leftOut, null);

        HibernateResult Fail(string why) => new("", 0, 0, 0, [], why);
    }

    /// <summary>Null when every file of the project (rebuildable folders aside) is in the archive with the same size and content.</summary>
    public static string? Verify(string archive, string project)
    {
        try
        {
            if (!File.Exists(archive)) return "The archive is missing.";
            var (files, _) = Contents(project);
            using var zip = ZipFile.OpenRead(archive);
            var entries = zip.Entries.Where(e => e.FullName != ManifestName)
                .ToDictionary(e => e.FullName, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                var name = Path.GetRelativePath(project, file).Replace('\\', '/');
                if (!entries.TryGetValue(name, out var entry)) return $"{name} is not in the archive; the project stays.";
                var info = new FileInfo(file);
                if (entry.Length != info.Length) return $"{name} changed after it was packed; the project stays.";
                if (entry.Crc32 != Crc(file)) return $"{name} differs from the archive; the project stays.";
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return "The archive or the project could not be read in full, so it cannot be checked; the project stays.";
        }
    }

    /// <summary>Unpacks an archive where its project was (or to target). Refuses to write into a folder that exists.</summary>
    public static (string? Folder, IReadOnlyList<string> RebuildWith, string? Error) Restore(string archive, string? target = null)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            var manifest = zip.GetEntry(ManifestName);
            if (manifest is null) return (null, [], "This archive was not made by Sparewise's hibernation.");
            using var doc = JsonDocument.Parse(manifest.Open());
            var folder = Path.GetFullPath(target ?? doc.RootElement.GetProperty("originalPath").GetString()!);
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
                return (null, [], $"{folder} already exists; nothing was unpacked over it.");
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName == ManifestName) continue;
                var path = Path.GetFullPath(Path.Combine(folder, entry.FullName));
                if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return (null, [], "The archive holds a path outside its project; nothing more was unpacked.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path);
            }
            var rebuild = doc.RootElement.TryGetProperty("rebuildWith", out var r)
                ? r.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : [];
            return (folder, rebuild, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException)
        {
            return (null, [], $"The archive could not be unpacked: {ex.Message}");
        }
    }

    public sealed record Archive(string Path, string OriginalPath, long Bytes, DateTime MadeUtc, bool OriginalThere);

    /// <summary>The archives hibernation made in a folder, newest first; files without its manifest are not listed.</summary>
    public static IReadOnlyList<Archive> ListArchives(string folder)
    {
        var found = new List<Archive>();
        if (!Directory.Exists(folder)) return found;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.zip"))
        {
            try
            {
                using var zip = ZipFile.OpenRead(file.FullName);
                if (zip.GetEntry(ManifestName) is not { } manifest) continue;
                using var doc = JsonDocument.Parse(manifest.Open());
                var original = doc.RootElement.GetProperty("originalPath").GetString() ?? "";
                found.Add(new Archive(file.FullName, original, file.Length, file.LastWriteTimeUtc,
                    Directory.Exists(original) && Directory.EnumerateFileSystemEntries(original).Any()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException) { }
        }
        return found.OrderByDescending(a => a.MadeUtc).ToList();
    }

    /// <summary>The commands that bring back what was left out, from the project's own files.</summary>
    internal static List<string> RebuildCommands(string project)
    {
        var commands = new List<string>();
        bool Has(string f) => File.Exists(Path.Combine(project, f));
        if (Has("pnpm-lock.yaml")) commands.Add("pnpm install");
        else if (Has("yarn.lock")) commands.Add("yarn install");
        else if (Has("bun.lockb") || Has("bun.lock")) commands.Add("bun install");
        else if (Has("package.json")) commands.Add("npm install");
        if (Has("uv.lock")) commands.Add("uv sync");
        else if (Has("poetry.lock")) commands.Add("poetry install");
        else if (Has("requirements.txt")) commands.Add("python -m venv .venv, then pip install -r requirements.txt");
        if (Has("Cargo.toml")) commands.Add("cargo build");
        if (Directory.EnumerateFiles(project, "*.sln").Any() || Directory.EnumerateFiles(project, "*.csproj").Any()) commands.Add("dotnet restore");
        if (Has("composer.json")) commands.Add("composer install");
        if (Has("pubspec.yaml")) commands.Add("flutter pub get");
        return commands;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>The CRC-32 zip archives store for each file.</summary>
    internal static uint Crc(string file)
    {
        var crc = 0xFFFFFFFFu;
        var buffer = new byte[81920];
        using var stream = AccessTimePreservingFile.OpenRead(file);
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            for (var i = 0; i < read; i++) crc = CrcTable[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
