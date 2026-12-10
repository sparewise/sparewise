using System.IO.Enumeration;

namespace DevStorage.Core.Analysis;

/// <summary>What kind of file, for filtering: the groups people think in.</summary>
public enum FileKind { Video, Picture, Music, Archive, DiskImage, Installer, Document, Other }

public sealed record LargeFile(string Path, long Bytes, DateTime LastWriteUtc, FileKind Kind);

/// <summary>
/// The largest files under a folder or drive, like TreeSize's or CleanMyMac's
/// "large and old files". Reads folder listings only: no file is opened, so no
/// "last used" date changes. Links are not followed; cloud-only files are left
/// out, since they take no space on this disk. Only the biggest are kept while
/// walking, so a whole drive needs little memory.
/// </summary>
public static class LargestFiles
{
    private static readonly Dictionary<string, FileKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = FileKind.Video, [".mov"] = FileKind.Video, [".mkv"] = FileKind.Video, [".avi"] = FileKind.Video,
        [".wmv"] = FileKind.Video, [".webm"] = FileKind.Video, [".m4v"] = FileKind.Video, [".mts"] = FileKind.Video,
        [".jpg"] = FileKind.Picture, [".jpeg"] = FileKind.Picture, [".png"] = FileKind.Picture, [".heic"] = FileKind.Picture,
        [".raw"] = FileKind.Picture, [".cr2"] = FileKind.Picture, [".cr3"] = FileKind.Picture, [".nef"] = FileKind.Picture,
        [".arw"] = FileKind.Picture, [".dng"] = FileKind.Picture, [".psd"] = FileKind.Picture, [".tif"] = FileKind.Picture, [".tiff"] = FileKind.Picture,
        [".mp3"] = FileKind.Music, [".wav"] = FileKind.Music, [".flac"] = FileKind.Music, [".m4a"] = FileKind.Music, [".aac"] = FileKind.Music,
        [".zip"] = FileKind.Archive, [".7z"] = FileKind.Archive, [".rar"] = FileKind.Archive, [".tar"] = FileKind.Archive,
        [".gz"] = FileKind.Archive, [".xz"] = FileKind.Archive,
        [".iso"] = FileKind.DiskImage, [".img"] = FileKind.DiskImage, [".vhd"] = FileKind.DiskImage, [".vhdx"] = FileKind.DiskImage,
        [".vmdk"] = FileKind.DiskImage, [".qcow2"] = FileKind.DiskImage,
        [".exe"] = FileKind.Installer, [".msi"] = FileKind.Installer, [".msix"] = FileKind.Installer, [".appx"] = FileKind.Installer,
        [".dmg"] = FileKind.Installer, [".pkg"] = FileKind.Installer,
        [".pdf"] = FileKind.Document, [".docx"] = FileKind.Document, [".pptx"] = FileKind.Document, [".xlsx"] = FileKind.Document
    };

    public static FileKind KindOf(string path) =>
        Kinds.TryGetValue(System.IO.Path.GetExtension(path), out var k) ? k : FileKind.Other;

    public static Task<IReadOnlyList<LargeFile>> FindAsync(string root, int top = 100, CancellationToken ct = default, IProgress<long>? filesRead = null) =>
        Task.Run(() => Find(root, top, ct, filesRead), ct);

    /// <summary>The largest files from the drive map's file list (no disk reads: answers in about a second).</summary>
    public static Task<IReadOnlyList<LargeFile>> FindAsync(FileIndex index, string folder, int top = 100, CancellationToken ct = default) =>
        Task.Run(() => Top(index.Under(folder, ct).Select(f => (f.Path, f.Bytes, f.LastWriteUtc)), top, ct, null), ct);

    public static IReadOnlyList<LargeFile> Find(string root, int top = 100, CancellationToken ct = default, IProgress<long>? filesRead = null)
    {
        if (!Directory.Exists(root) || top <= 0) return [];

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | Scanning.CloudPlaceholder.Attributes
        };

        var files = new FileSystemEnumerable<(string, long, DateTime)>(root,
            (ref FileSystemEntry e) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory
        };

        return Top(files, top, ct, filesRead);
    }

    /// <summary>The <paramref name="top"/> largest of the files, largest first; says every 20,000 files how many were read.</summary>
    private static IReadOnlyList<LargeFile> Top(IEnumerable<(string Path, long Bytes, DateTime Written)> files, int top, CancellationToken ct, IProgress<long>? filesRead)
    {
        if (top <= 0) return [];
        var keep = new PriorityQueue<(string Path, long Bytes, DateTime Written), long>();
        long read = 0;
        foreach (var (path, bytes, written) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (++read % 20_000 == 0) filesRead?.Report(read);
            if (keep.Count < top) keep.Enqueue((path, bytes, written), bytes);
            else if (bytes > keep.Peek().Bytes) keep.EnqueueDequeue((path, bytes, written), bytes);
        }

        var result = new List<LargeFile>(keep.Count);
        while (keep.TryDequeue(out var f, out _)) result.Add(new LargeFile(f.Path, f.Bytes, f.Written, KindOf(f.Path)));
        result.Reverse();
        return result;
    }
}
