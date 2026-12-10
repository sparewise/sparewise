using System.IO.Compression;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Compression;

public sealed record CompressionEstimate(long SampledBytes, long EstimatedCompressedBytes, int FilesSampled)
{
    /// <summary>Fraction of the sampled bytes expected to be saved (0 to 1).</summary>
    public double SavingFraction => SampledBytes == 0 ? 0 : 1 - (double)EstimatedCompressedBytes / SampledBytes;
}

public sealed record CompressionResult(bool Succeeded, long OnDiskBefore, long OnDiskAfter, string? Error)
{
    public long SavedBytes => Math.Max(0, OnDiskBefore - OnDiskAfter);
}

/// <summary>
/// Transparent Windows file compression (the Windows Overlay Filter, as used by
/// "compact /exe"). Files stay where they are and open normally; only the space
/// they take on disk shrinks. Fully reversible with <see cref="Decompress"/>.
///
/// This is the one action that frees space immediately without removing
/// anything, which is why the autopilot relies on it. It suits read-mostly
/// folders: a file that is later rewritten is stored uncompressed again, and
/// archives, media and model weights barely shrink, hence the estimate first.
/// </summary>
public static class WofCompressor
{
    public const long DefaultSampleBytes = 16L * 1024 * 1024;   // 64 MB took minutes across many folders; 16 MB estimates as well

    /// <summary>Below this estimated saving, compression is not worth offering.</summary>
    public const double MinimumWorthwhileSaving = 0.20;

    /// <summary>The most files one estimate opens.</summary>
    public const int MaxSampleFiles = 400;

    /// <summary>
    /// Estimates the saving by compressing a sample with Deflate. Deflate is a
    /// reasonable stand-in for XPRESS (both LZ77 family); the real result is
    /// measured after compressing, and only the measured number is ever reported
    /// as saved.
    /// </summary>
    public static CompressionEstimate Estimate(string directory, long maxSampleBytes = DefaultSampleBytes)
    {
        long sampled = 0, compressed = 0;
        var files = 0;

        foreach (var file in EnumerateFiles(directory))
        {
            // Bytes or files, whichever comes first: in a cache of tiny files, opening them is the cost, and a
            // couple of thousand already says how well the folder compresses.
            if (sampled >= maxSampleBytes || files >= MaxSampleFiles) break;

            try
            {
                // The user's files: read without disturbing access times.
                using var input = AccessTimePreservingFile.OpenRead(file);
                var counter = new CountingStream();
                using (var deflate = new DeflateStream(counter, CompressionLevel.Fastest, leaveOpen: true))
                {
                    var remaining = maxSampleBytes - sampled;
                    var buffer = new byte[81920];
                    int read;
                    while (remaining > 0 && (read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining))) > 0)
                    {
                        deflate.Write(buffer, 0, read);
                        sampled += read;
                        remaining -= read;
                    }
                }

                compressed += counter.Length;
                files++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or unreadable files are simply not part of the sample.
            }
        }

        return new CompressionEstimate(sampled, compressed, files);
    }

    public static CompressionResult Compress(string directory) => Run(directory, compress: true);

    public static CompressionResult Decompress(string directory) => Run(directory, compress: false);

    /// <summary>
    /// Compresses or decompresses every file under <paramref name="directory"/>,
    /// file by file. The walk never enters a link (junction or symbolic link), so
    /// nothing outside the folder is touched, which "compact /s" did not guarantee.
    /// Files in use are left as they are.
    /// </summary>
    private static CompressionResult Run(string directory, bool compress)
    {
        if (!OperatingSystem.IsWindows())
            return new CompressionResult(false, 0, 0, "Shrinking files in place is a Windows feature.");

        if (!Directory.Exists(directory))
            return new CompressionResult(false, 0, 0, "The folder does not exist.");

        var sizer = new DirectorySizer(probeEveryFile: true);
        var before = sizer.MeasureAsync(directory).GetAwaiter().GetResult().SizeBytes;
        var failed = 0;

        try
        {
            foreach (var file in EnumerateFiles(directory))
            {
                // A hard-linked file is one set of data with names elsewhere too (pnpm
                // links its store into every node_modules). Compressing it would change
                // files outside this folder, so it is left alone.
                if (FileIdentityProbe.TryProbe(file, out var identity) && identity.LinkCount > 1) continue;

                var result = compress ? WofApi.Compress(file, WofApi.Xpress8K) : WofApi.Decompress(file);
                if (result == WofFileResult.Failed) failed++;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new CompressionResult(false, before, before, "This version of Windows cannot shrink files in place.");
        }

        var after = sizer.MeasureAsync(directory).GetAwaiter().GetResult().SizeBytes;
        return new CompressionResult(true, before, after,
            failed == 0 ? null : $"{failed} file(s) could not be {(compress ? "shrunk" : "put back to full size")} and were left as they were.");
    }

    private static IEnumerable<string> EnumerateFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | Scanning.CloudPlaceholder.Attributes
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Counts bytes written, discarding them.</summary>
    private sealed class CountingStream : Stream
    {
        public override long Length => _length;
        private long _length;

        public override void Write(byte[] buffer, int offset, int count) => _length += count;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
