using System.Security.Cryptography;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Cleanup;

/// <summary>Why a folder cannot be moved to that place.</summary>
public enum MoveProblem { None, SameDrive, NotEnoughSpace, AlreadyThere, InsideItself, SourceMissing, HasLinks }

/// <summary>What copying and checking found.</summary>
public sealed record CopyResult(int Files, long Bytes, IReadOnlyList<string> Mismatched, IReadOnlyList<string> Failed)
{
    /// <summary>Every file was copied and reads back identical: only then may the originals go.</summary>
    public bool AllVerified => Files > 0 && Mismatched.Count == 0 && Failed.Count == 0;
}

/// <summary>
/// Moves a folder of the person's own files to another drive (an SD card, a USB
/// drive) without ever risking them: copy every file, read each copy back and
/// compare its SHA-256 with the original's, and only when every single file
/// matches may the originals be removed, to the Recycle Bin as everywhere else.
/// Anything that does not match, cannot be read, or exists only in the cloud
/// (it would have to be downloaded first) fails the whole move and the originals
/// stay exactly where they are.
///
/// Originals are read without touching their access times; copies keep the
/// originals' modified dates.
/// </summary>
public static class VerifiedMove
{
    /// <summary>Room left over on the destination, so a full card never stops a copy halfway.</summary>
    public const long Margin = 100L * 1024 * 1024;

    public static string TargetFor(string source, string destinationFolder) =>
        Path.Combine(destinationFolder, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

    public static MoveProblem Check(string source, string destinationFolder, long sourceBytes, Func<string, long?> freeBytes)
    {
        if (!Directory.Exists(source)) return MoveProblem.SourceMissing;
        var src = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var dest = Path.GetFullPath(destinationFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (dest.StartsWith(src, StringComparison.OrdinalIgnoreCase)) return MoveProblem.InsideItself;
        // Junctions, symbolic links and cloud placeholders can point elsewhere or hold nothing here:
        // a copy could not prove it holds everything, so such a folder is not moved at all.
        if (new DirectoryInfo(source).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Any(i => (i.Attributes & FileAttributes.ReparsePoint) != 0 || CloudPlaceholder.IsCloudOnly(i.Attributes)))
            return MoveProblem.HasLinks;
        if (string.Equals(Path.GetPathRoot(src), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase)) return MoveProblem.SameDrive;
        if (Directory.Exists(TargetFor(source, destinationFolder)) || File.Exists(TargetFor(source, destinationFolder))) return MoveProblem.AlreadyThere;
        if (freeBytes(destinationFolder) is not { } free || free < sourceBytes + Margin) return MoveProblem.NotEnoughSpace;
        return MoveProblem.None;
    }

    public static CopyResult CopyAndVerify(string source, string destinationFolder,
        IProgress<(int Files, long Bytes)>? progress = null, CancellationToken ct = default) =>
        CopyAndVerify(source, destinationFolder, progress, ct, afterCopy: null);

    /// <summary>The same, with a hook that runs between copying and checking (tests use it to damage a copy).</summary>
    internal static CopyResult CopyAndVerify(string source, string destinationFolder,
        IProgress<(int Files, long Bytes)>? progress, CancellationToken ct, Action<string>? afterCopy)
    {
        var target = TargetFor(source, destinationFolder);
        var files = new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0
        }).ToList();

        int done = 0;
        long bytes = 0;
        var mismatched = new List<string>();
        var failed = new List<string>();

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file.FullName);
            var copy = Path.Combine(target, relative);
            try
            {
                if (CloudPlaceholder.IsCloudOnly(file.Attributes) || (file.Attributes & FileAttributes.ReparsePoint) != 0) { failed.Add(relative); continue; }

                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                byte[] originalHash;
                using (var input = AccessTimePreservingFile.OpenRead(file.FullName))
                using (var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[1024 * 1024];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        sha.AppendData(buffer, 0, read);
                        output.Write(buffer, 0, read);
                    }
                    output.Flush(flushToDisk: true);
                    originalHash = sha.GetHashAndReset();
                }
                File.SetLastWriteTimeUtc(copy, file.LastWriteTimeUtc);
                afterCopy?.Invoke(copy);

                // Read the copy back from the destination and compare.
                byte[] copyHash;
                using (var check = File.OpenRead(copy)) copyHash = SHA256.HashData(check);
                if (!copyHash.AsSpan().SequenceEqual(originalHash)) { mismatched.Add(relative); continue; }

                done++;
                bytes += file.Length;
                progress?.Report((done, bytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(relative);
            }
        }

        // Empty folders come along too, so the copy has the same shape.
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));

        return new CopyResult(done, bytes, mismatched, failed);
    }

}
