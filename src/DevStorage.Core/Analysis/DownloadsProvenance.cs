using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public sealed record DownloadedFile(
    string Path, long Bytes, DateTime? LastWriteUtc, string? SourceUrl, string? SourceHost, bool LooksLikeInstaller)
{
    /// <summary>A model file (GGUF, safetensors, checkpoint) a local AI tool such as KoboldCpp or llama.cpp may
    /// load straight from Downloads, so removing it can break that tool. Usually downloadable again.</summary>
    public bool LooksLikeAiModel => DownloadsProvenance.IsAiModelFile(Path);
}

public sealed record DownloadsReport(string Folder, IReadOnlyList<DownloadedFile> Files)
{
    public long TotalBytes => Files.Sum(f => f.Bytes);
    public long WithSourceBytes => Files.Where(f => f.SourceUrl is not null).Sum(f => f.Bytes);
}

/// <summary>
/// Where each large file in Downloads came from.
///
/// Windows records the download address of every file a browser saves, in a
/// hidden stream on the file (Zone.Identifier, the "mark of the web"). For
/// installers and archives that is the address they can usually be fetched
/// from again. The record is shown as what it is: the recorded source, not a
/// check that the file is still available there. Nothing here deletes anything;
/// Downloads is never removable by this tool.
/// </summary>
public static class DownloadsProvenance
{
    public const long DefaultMinimumBytes = 50L * 1024 * 1024;

    private static readonly string[] InstallerExtensions =
    [
        ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".zip", ".7z", ".rar", ".iso", ".img",
        ".dmg", ".pkg", ".tar", ".gz", ".tgz", ".xz", ".bz2", ".whl", ".nupkg", ".vsix", ".jar"
    ];

    private static readonly string[] AiModelExtensions = [".gguf", ".safetensors", ".ckpt"];

    public static bool IsAiModelFile(string path) =>
        AiModelExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string DefaultFolder =>
        KnownFolders.Downloads;

    public static DownloadsReport Analyse(string? folder = null, long minimumBytes = DefaultMinimumBytes)
    {
        folder ??= DefaultFolder;
        var files = new List<DownloadedFile>();
        if (!Directory.Exists(folder)) return new DownloadsReport(folder, files);

        IEnumerable<FileInfo> candidates;
        try
        {
            // Top level only: Downloads is where browsers save; sub-folders are
            // usually the user's own organising and are not guessed at.
            candidates = new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DownloadsReport(folder, files);
        }

        foreach (var file in candidates)
        {
            if (file.Length < minimumBytes) continue;

            var url = OperatingSystem.IsWindows() ? ReadSourceUrl(file.FullName) : null;
            string? host = null;
            if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                host = uri.Host;
            else
                url = null;   // "about:internet" and other placeholders are not a source

            files.Add(new DownloadedFile(
                file.FullName, file.Length, file.LastWriteTimeUtc, url, host,
                InstallerExtensions.Any(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))));
        }

        return new DownloadsReport(folder, files.OrderByDescending(f => f.Bytes).ToList());
    }

    /// <summary>HostUrl from the file's Zone.Identifier stream, read without touching its access time.</summary>
    internal static string? ReadSourceUrl(string path)
    {
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(path + ":Zone.Identifier");
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase))
                    return line["HostUrl=".Length..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // No stream (not downloaded by a browser, or copied from elsewhere).
        }

        return null;
    }
}
