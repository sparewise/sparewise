using System.IO.Enumeration;

namespace DevStorage.Core.Analysis;

/// <summary>The kinds the file-type breakdown and the search's <c>type:</c> filter use.</summary>
public enum FileType { Video, Picture, Music, Archive, Installer, DiskImage, AiModel, CodeBuild, Document, WindowsPrograms, Other }

/// <summary>One kind's share of a folder.</summary>
public sealed record FileTypeTotal(FileType Type, long Bytes, long Count);

/// <summary>Bytes and counts by kind under a folder, every kind listed (largest first).</summary>
public sealed record FileTypeBreakdown(string Root, IReadOnlyList<FileTypeTotal> Types, long TotalBytes, long TotalCount);

/// <summary>A file as a folder listing describes it: no file is opened to learn any of this.</summary>
public sealed record FileFacts(string Path, long Bytes, DateTime LastWriteUtc, DateTime LastAccessUtc);

/// <summary>
/// What kind of file something is, from its name, folder and size only, like WizTree's or
/// TreeSize's "file types" view. The walk reads folder listings and never opens a file, so no
/// last-access date changes; links and junctions are not followed and cloud-only files are left
/// out, since they take no space on this disk.
/// </summary>
public static class FileTypes
{
    /// <summary>Model files this size or more count as AI models when they are .bin, .pt and the like in a model folder.</summary>
    public const long ModelMinimumBytes = 100L * 1024 * 1024;

    private static readonly HashSet<string> AlwaysModel = new(StringComparer.OrdinalIgnoreCase) { ".gguf", ".safetensors" };
    private static readonly HashSet<string> MaybeModel = new(StringComparer.OrdinalIgnoreCase) { ".bin", ".pt", ".pth", ".ckpt", ".onnx" };

    private static readonly HashSet<string> ModelFolders = new(StringComparer.OrdinalIgnoreCase)
    { "models", "model", ".ollama", "huggingface", "hub", "lm-studio", ".lmstudio", "checkpoints", "loras", "stable-diffusion" };

    private static readonly HashSet<string> BuildFolders = new(StringComparer.OrdinalIgnoreCase)
    { "node_modules", "bin", "obj", "target", "build", "dist", ".gradle", "__pycache__", ".venv", "venv", ".next", ".nuxt", ".turbo", ".parcel-cache", "out" };

    /// <summary>Folders that hold Windows itself and installed programs: what is inside is "Windows and programs".</summary>
    private static readonly string[][] SystemFolders =
    [
        ["Windows"], ["Program Files"], ["Program Files (x86)"], ["ProgramData"], ["AppData", "Local", "Programs"],
        ["$Recycle.Bin"], ["System Volume Information"], ["Recovery"]
    ];

    /// <summary>Files that are part of Windows or a program wherever they are (libraries, drivers, language packs).</summary>
    private static readonly HashSet<string> SystemExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".dll", ".sys", ".mui", ".cat", ".manifest", ".winmd", ".drv", ".ocx", ".cpl", ".efi", ".etl", ".evtx", ".regtrans-ms", ".blf" };

    /// <summary>The page file, swap file and hibernation file at a drive's root are Windows' own.</summary>
    private static readonly HashSet<string> SystemRootFiles = new(StringComparer.OrdinalIgnoreCase)
    { "pagefile.sys", "swapfile.sys", "hiberfil.sys", "DumpStack.log", "DumpStack.log.tmp" };

    private static readonly Dictionary<string, FileType> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = FileType.Video, [".mov"] = FileType.Video, [".mkv"] = FileType.Video, [".avi"] = FileType.Video,
        [".wmv"] = FileType.Video, [".webm"] = FileType.Video, [".m4v"] = FileType.Video, [".mts"] = FileType.Video, [".m2ts"] = FileType.Video,
        [".jpg"] = FileType.Picture, [".jpeg"] = FileType.Picture, [".png"] = FileType.Picture, [".heic"] = FileType.Picture,
        [".gif"] = FileType.Picture, [".bmp"] = FileType.Picture, [".webp"] = FileType.Picture,
        [".raw"] = FileType.Picture, [".cr2"] = FileType.Picture, [".cr3"] = FileType.Picture, [".nef"] = FileType.Picture,
        [".arw"] = FileType.Picture, [".dng"] = FileType.Picture, [".psd"] = FileType.Picture, [".tif"] = FileType.Picture, [".tiff"] = FileType.Picture,
        [".mp3"] = FileType.Music, [".wav"] = FileType.Music, [".flac"] = FileType.Music, [".m4a"] = FileType.Music,
        [".aac"] = FileType.Music, [".ogg"] = FileType.Music, [".wma"] = FileType.Music,
        [".zip"] = FileType.Archive, [".7z"] = FileType.Archive, [".rar"] = FileType.Archive, [".tar"] = FileType.Archive,
        [".gz"] = FileType.Archive, [".xz"] = FileType.Archive, [".bz2"] = FileType.Archive, [".tgz"] = FileType.Archive, [".zst"] = FileType.Archive,
        [".exe"] = FileType.Installer, [".msi"] = FileType.Installer, [".msix"] = FileType.Installer, [".msixbundle"] = FileType.Installer,
        [".appx"] = FileType.Installer, [".appxbundle"] = FileType.Installer, [".dmg"] = FileType.Installer, [".pkg"] = FileType.Installer,
        [".iso"] = FileType.DiskImage, [".img"] = FileType.DiskImage, [".vhd"] = FileType.DiskImage, [".vhdx"] = FileType.DiskImage,
        [".vmdk"] = FileType.DiskImage, [".qcow2"] = FileType.DiskImage,
        [".pdf"] = FileType.Document, [".doc"] = FileType.Document, [".docx"] = FileType.Document, [".xls"] = FileType.Document,
        [".xlsx"] = FileType.Document, [".ppt"] = FileType.Document, [".pptx"] = FileType.Document, [".odt"] = FileType.Document,
        [".rtf"] = FileType.Document, [".txt"] = FileType.Document, [".md"] = FileType.Document, [".csv"] = FileType.Document, [".epub"] = FileType.Document,
        [".cs"] = FileType.CodeBuild, [".js"] = FileType.CodeBuild, [".ts"] = FileType.CodeBuild, [".py"] = FileType.CodeBuild,
        [".java"] = FileType.CodeBuild, [".c"] = FileType.CodeBuild, [".cpp"] = FileType.CodeBuild, [".h"] = FileType.CodeBuild,
        [".go"] = FileType.CodeBuild, [".rs"] = FileType.CodeBuild, [".pdb"] = FileType.CodeBuild, [".obj"] = FileType.CodeBuild,
        [".o"] = FileType.CodeBuild, [".class"] = FileType.CodeBuild, [".jar"] = FileType.CodeBuild, [".pyc"] = FileType.CodeBuild
    };

    /// <summary>The kind of one file, from its path and size. Pure.</summary>
    public static FileType Classify(string path, long bytes)
    {
        var ext = Path.GetExtension(path);
        var folders = Folders(path);

        if (AlwaysModel.Contains(ext)) return FileType.AiModel;
        if (MaybeModel.Contains(ext) && bytes >= ModelMinimumBytes && folders.Any(ModelFolders.Contains)) return FileType.AiModel;
        // Inside build output everything (pictures and installers too) is build output: it rebuilds.
        if (folders.Any(BuildFolders.Contains)) return FileType.CodeBuild;
        if (InSystemFolder(folders) || folders.Length <= 1 && SystemRootFiles.Contains(Path.GetFileName(path)))
        {
            // Pictures, documents and videos a program ships stay what they are; everything else there is Windows and programs.
            return ByExtension.TryGetValue(ext, out var shipped) && shipped is not (FileType.Installer or FileType.CodeBuild or FileType.Archive)
                ? shipped : FileType.WindowsPrograms;
        }
        if (SystemExtensions.Contains(ext)) return FileType.WindowsPrograms;
        return ByExtension.TryGetValue(ext, out var t) ? t : FileType.Other;
    }

    /// <summary>A path below Windows, Program Files, ProgramData or a user's AppData\Local\Programs (any drive, any user).</summary>
    private static bool InSystemFolder(string[] folders)
    {
        // folders[0] is the drive ("C:"); system folders sit at the root, AppData\Local\Programs under Users\NAME.
        foreach (var seq in SystemFolders)
            for (var i = 1; i + seq.Length <= folders.Length; i++)
            {
                if (seq.Length == 1 && i != 1) break;   // Windows / Program Files only at the root
                var match = true;
                for (var j = 0; j < seq.Length && match; j++) match = string.Equals(folders[i + j], seq[j], StringComparison.OrdinalIgnoreCase);
                if (match) return true;
            }
        return false;
    }

    private static string[] Folders(string path)
    {
        var dir = Path.GetDirectoryName(path);
        return string.IsNullOrEmpty(dir) ? [] : dir.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Adds up files by kind. Pure, for tests and for walks that already have the files.</summary>
    public static FileTypeBreakdown Summarise(string root, IEnumerable<(string Path, long Bytes)> files)
    {
        var bytes = new long[Enum.GetValues<FileType>().Length];
        var counts = new long[bytes.Length];
        foreach (var (path, size) in files)
        {
            var t = (int)Classify(path, size);
            bytes[t] += size;
            counts[t]++;
        }
        var types = Enum.GetValues<FileType>().Select(t => new FileTypeTotal(t, bytes[(int)t], counts[(int)t]))
            .OrderByDescending(t => t.Bytes).ThenBy(t => t.Type).ToList();
        return new FileTypeBreakdown(root, types, bytes.Sum(), counts.Sum());
    }

    /// <summary>The breakdown of everything under a folder.</summary>
    public static FileTypeBreakdown Breakdown(string root, CancellationToken ct = default) =>
        Summarise(root, Walk(root, ct).Select(f => (f.Path, f.Bytes)));

    public static Task<FileTypeBreakdown> BreakdownAsync(string root, CancellationToken ct = default) =>
        Task.Run(() => Breakdown(root, ct), ct);

    /// <summary>As the walk above, reporting files read so far about ten times a second.</summary>
    public static Task<FileTypeBreakdown> BreakdownAsync(string root, IProgress<long>? filesRead, CancellationToken ct = default) =>
        Task.Run(() => Summarise(root, Counted(Walk(root, ct), filesRead).Select(f => (f.Path, f.Bytes))), ct);

    /// <summary>The breakdown from a map's file index: no folder is listed.</summary>
    public static FileTypeBreakdown Breakdown(FileIndex index, string root, CancellationToken ct = default) =>
        Summarise(Path.GetFullPath(root), index.Under(root, ct).Select(f => (f.Path, f.Bytes)));

    public static Task<FileTypeBreakdown> BreakdownAsync(FileIndex index, string root, CancellationToken ct = default) =>
        Task.Run(() => Breakdown(index, root, ct), ct);

    /// <summary>Passes files through, reporting how many so far at most ten times a second.</summary>
    internal static IEnumerable<FileFacts> Counted(IEnumerable<FileFacts> files, IProgress<long>? progress)
    {
        if (progress is null) { foreach (var f in files) yield return f; yield break; }
        long n = 0, last = Environment.TickCount64;
        foreach (var f in files)
        {
            n++;
            if ((n & 0x3FF) == 0 && Environment.TickCount64 - last >= 100) { last = Environment.TickCount64; progress.Report(n); }
            yield return f;
        }
        progress.Report(n);
    }

    /// <summary>
    /// Every file under a folder, from folder listings only (names, sizes, dates). Links,
    /// junctions and cloud-only files are skipped; folders Windows refuses are passed over.
    /// </summary>
    public static IEnumerable<FileFacts> Walk(string root, CancellationToken ct = default)
    {
        if (!Directory.Exists(root)) yield break;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | Scanning.CloudPlaceholder.Attributes
        };
        var files = new FileSystemEnumerable<FileFacts>(root,
            (ref FileSystemEntry e) => new FileFacts(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime, e.LastAccessTimeUtc.UtcDateTime), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory
        };
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            yield return f;
        }
    }
}
