using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace DevStorage.Core.Scanning;

/// <summary>
/// lstat(2) on macOS and Linux: link count, inode and allocated blocks, read
/// without opening the file, so the access time is never disturbed.
///
/// struct stat has a different layout on each platform, and a C# struct that
/// is right on one is silently wrong on another. So the call fills a raw buffer
/// and each field is read at the offset documented for that platform. Anything
/// not listed is reported as unsupported, which callers already treat as "no
/// identity known" — the same answer as before this existed, never a guess.
/// </summary>
internal static unsafe class UnixFileStat
{
    private sealed record Layout(
        int DeviceOffset, bool DeviceIs64,
        int InodeOffset,
        int LinkCountOffset, int LinkCountSize,
        int BlocksOffset);

    // Linux x86_64 (glibc and musl): dev, ino, nlink(8), mode, uid, gid, pad,
    // rdev, size, blksize(8), blocks.
    private static readonly Layout LinuxX64 = new(0, true, 8, 16, 8, 64);

    // Linux arm64, the asm-generic layout: dev, ino, mode, nlink(4), uid, gid,
    // rdev, pad, size, blksize(4), pad, blocks.
    private static readonly Layout LinuxArm64 = new(0, true, 8, 20, 4, 64);

    // macOS 64-bit-inode stat, the same on arm64 and x86_64: dev(4), mode(2),
    // nlink(2), ino, uid, gid, rdev, four timespecs, size, blocks.
    private static readonly Layout MacOS = new(0, false, 8, 6, 2, 104);

    private const int BufferSize = 256; // larger than every layout above

    private static readonly Lazy<Binding?> Bound = new(Bind);

    public static bool IsSupported => Bound.Value is not null;

    public static bool TryStat(string path, out FileIdentity identity)
    {
        identity = default;

        var binding = Bound.Value;
        if (binding is null) return false;

        var buffer = stackalloc byte[BufferSize];
        new Span<byte>(buffer, BufferSize).Clear();

        var pathBytes = System.Text.Encoding.UTF8.GetBytes(path + '\0');

        int result;
        fixed (byte* p = pathBytes)
            result = binding.Call(p, buffer);

        if (result != 0) return false;

        var span = new ReadOnlySpan<byte>(buffer, BufferSize);
        var layout = binding.Layout;

        var device = layout.DeviceIs64
            ? BinaryPrimitives.ReadUInt64LittleEndian(span[layout.DeviceOffset..])
            : BinaryPrimitives.ReadUInt32LittleEndian(span[layout.DeviceOffset..]);

        var inode = BinaryPrimitives.ReadUInt64LittleEndian(span[layout.InodeOffset..]);

        var links = layout.LinkCountSize switch
        {
            8 => BinaryPrimitives.ReadUInt64LittleEndian(span[layout.LinkCountOffset..]),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(span[layout.LinkCountOffset..]),
            _ => BinaryPrimitives.ReadUInt16LittleEndian(span[layout.LinkCountOffset..])
        };

        // st_blocks is in 512-byte units on both systems, whatever the block size.
        var blocks = BinaryPrimitives.ReadInt64LittleEndian(span[layout.BlocksOffset..]);

        // A file that exists has at least one link. Zero means the layout does
        // not match this system after all, and the answer cannot be trusted.
        if (links == 0 || blocks < 0) return false;

        identity = new FileIdentity(
            OnDiskBytes: blocks * 512,
            LinkCount: (int)Math.Min(links, int.MaxValue),
            Identity: ((uint)(device ^ (device >> 32)), inode));

        return true;
    }

    private sealed class Binding(Layout layout, delegate* unmanaged<byte*, byte*, int> lstat,
        delegate* unmanaged<int, byte*, byte*, int> lxstat, int statVersion)
    {
        public Layout Layout { get; } = layout;

        public int Call(byte* path, byte* buffer) =>
            lstat != null ? lstat(path, buffer) : lxstat(statVersion, path, buffer);
    }

    private static Binding? Bind()
    {
        try
        {
            var arch = RuntimeInformation.ProcessArchitecture;

            if (OperatingSystem.IsMacOS())
            {
                if (!NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var libSystem)) return null;

                // On Intel Macs plain lstat is the legacy 32-bit-inode variant.
                var name = arch == Architecture.X64 ? "lstat$INODE64" : "lstat";
                return NativeLibrary.TryGetExport(libSystem, name, out var fn)
                    ? new Binding(MacOS, (delegate* unmanaged<byte*, byte*, int>)fn, null, 0)
                    : null;
            }

            if (OperatingSystem.IsLinux())
            {
                var layout = arch switch
                {
                    Architecture.X64 => LinuxX64,
                    Architecture.Arm64 => LinuxArm64,
                    _ => null
                };
                if (layout is null) return null;

                string[] candidates = ["libc.so.6", "libc.musl-x86_64.so.1", "libc.musl-aarch64.so.1", "libc.so"];
                foreach (var candidate in candidates)
                {
                    if (!NativeLibrary.TryLoad(candidate, out var libc)) continue;

                    if (NativeLibrary.TryGetExport(libc, "lstat", out var fn))
                        return new Binding(layout, (delegate* unmanaged<byte*, byte*, int>)fn, null, 0);

                    // glibc before 2.33 exports only the versioned form.
                    if (NativeLibrary.TryGetExport(libc, "__lxstat", out var versioned))
                    {
                        var statVersion = arch == Architecture.X64 ? 1 : 0;
                        return new Binding(layout, null, (delegate* unmanaged<int, byte*, byte*, int>)versioned, statVersion);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
        }

        return null;
    }
}
