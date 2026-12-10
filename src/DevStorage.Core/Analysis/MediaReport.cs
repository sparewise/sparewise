using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public sealed record LargeMediaFile(string Path, long Bytes, DateTime LastUsedUtc, bool CloudOnly);

public sealed record MediaReportResult(
    IReadOnlyList<string> Folders, IReadOnlyList<LargeMediaFile> Largest, IReadOnlyList<DuplicateSet> Duplicates)
{
    public long DuplicateBytes => Duplicates.Sum(d => d.RecoverableBytes);
}

/// <summary>
/// For content creators: the largest videos, recordings, audio and raw photos
/// in the personal folders, and files saved more than once (byte-identical).
///
/// Report only. These are the person's own work, so nothing here is ever
/// offered for removal; the report exists so they can decide, for example to
/// move finished footage to an external drive. Cloud-only files (OneDrive
/// "files on demand") are listed from their size alone and never opened, since
/// reading one would download it.
/// </summary>
public static class MediaReport
{
    public const long DefaultMinimumBytes = 200L * 1024 * 1024;

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // video and recordings
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".mts", ".m2ts", ".wmv", ".flv", ".m4v", ".braw", ".r3d", ".mxf",
        // audio
        ".wav", ".flac", ".aiff", ".aif",
        // raw photos and large image projects
        ".cr2", ".cr3", ".nef", ".arw", ".dng", ".raf", ".orf", ".rw2", ".psd", ".psb", ".tif", ".tiff"
    };

    public static IReadOnlyList<string> DefaultFolders =>
        new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        }
        .Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public static async Task<MediaReportResult> AnalyseAsync(
        IReadOnlyList<string>? folders = null, long minimumBytes = DefaultMinimumBytes,
        bool findDuplicates = true, CancellationToken ct = default)
    {
        folders ??= DefaultFolders;
        var large = new List<LargeMediaFile>();

        foreach (var folder in folders)
        {
            foreach (var file in Enumerate(folder))
            {
                ct.ThrowIfCancellationRequested();
                if (file.Length < minimumBytes || !MediaExtensions.Contains(file.Extension)) continue;

                var used = file.LastAccessTimeUtc > file.LastWriteTimeUtc ? file.LastAccessTimeUtc : file.LastWriteTimeUtc;
                large.Add(new LargeMediaFile(file.FullName, file.Length, used, CloudPlaceholder.IsCloudOnly(file.Attributes)));
            }
        }

        IReadOnlyList<DuplicateSet> duplicates = findDuplicates
            ? await new DuplicateFinder().FindAsync(folders, null, ct).ConfigureAwait(false)
            : [];

        return new MediaReportResult(folders, large.OrderByDescending(f => f.Bytes).ToList(),
            duplicates.OrderByDescending(d => d.RecoverableBytes).ToList());
    }

    private static IEnumerable<FileInfo> Enumerate(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
