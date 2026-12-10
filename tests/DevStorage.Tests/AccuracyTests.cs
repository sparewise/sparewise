using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// Covers the two corrections that decide whether the reported number is
/// trustworthy: hard links counted once, and on-disk rather than logical size.
/// All files are created and deleted inside a sandbox.
/// </summary>
public sealed class AccuracyTests
{
    private readonly DirectorySizer _sizer = new();

    private const int Large = (int)DirectorySizer.ProbeThresholdBytes + 1024;

    [Fact]
    public async Task A_hard_linked_large_file_is_counted_once()
    {
        using var sandbox = new SandboxDirectory();
        var original = sandbox.CreateFile("original.bin", Large);
        var link = Path.Combine(sandbox.Root, "link.bin");

        if (!TryCreateHardLink(link, original)) return; // filesystem cannot; nothing to assert

        var result = await _sizer.MeasureAsync(sandbox.Root);

        // Two directory entries, one set of bytes on disk.
        Assert.Equal(2, result.FileCount);
        Assert.Equal(1, result.DeduplicatedLinks);
        Assert.Equal(Large, result.SizeBytes);

        // The uncorrected figure is kept so the correction is visible, not hidden.
        Assert.Equal(Large * 2L, result.LogicalBytes);
    }

    [Fact]
    public async Task Small_hard_linked_files_are_not_probed()
    {
        // Deliberate: probing every small file costs more than the error it fixes.
        using var sandbox = new SandboxDirectory();
        var original = sandbox.CreateFile("small.bin", 1024);
        var link = Path.Combine(sandbox.Root, "small-link.bin");

        if (!TryCreateHardLink(link, original)) return;

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(0, result.DeduplicatedLinks);
        Assert.Equal(2048, result.SizeBytes);
    }

    [Fact]
    public async Task A_sparse_file_is_counted_at_its_on_disk_size()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "sparse.bin");

        if (!TryCreateSparseFile(path, 64L * 1024 * 1024)) return;

        var result = await _sizer.MeasureAsync(sandbox.Root);

        // Logical length is 64 MB; almost none of it is allocated.
        Assert.True(result.SizeBytes < result.LogicalBytes,
            $"expected on-disk {result.SizeBytes} to be below logical {result.LogicalBytes}");
    }

    [Fact]
    public async Task A_probe_never_inflates_a_size()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile("plain.bin", Large);

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.True(result.SizeBytes <= result.LogicalBytes);
        Assert.Equal(Large, result.SizeBytes);
    }

    [Fact]
    public async Task Scanning_does_not_disturb_last_access_times()
    {
        // The probe opens a handle, and opening a file normally updates its
        // access time. Unchecked, that destroys the signal the product reports:
        // every scan would make everything look "used today". Verified on a real
        // machine before this guard existed, and it did exactly that.
        using var sandbox = new SandboxDirectory();
        var path = sandbox.CreateFile("probed.bin", Large);

        var pretendOld = new DateTime(2025, 1, 15, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(path, pretendOld);

        await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(pretendOld, File.GetLastAccessTimeUtc(path));
    }

    [Fact]
    public void A_direct_probe_leaves_the_access_time_alone()
    {
        using var sandbox = new SandboxDirectory();
        var path = sandbox.CreateFile("direct.bin", Large);

        var pretendOld = new DateTime(2024, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(path, pretendOld);

        Assert.True(FileIdentityProbe.TryProbe(path, out _));
        Assert.Equal(pretendOld, File.GetLastAccessTimeUtc(path));
    }

    [Fact]
    public void Probe_on_a_missing_file_fails_quietly()
    {
        using var sandbox = new SandboxDirectory();

        Assert.False(FileIdentityProbe.TryProbe(
            Path.Combine(sandbox.Root, "does-not-exist.bin"), out _));
    }

    [Fact]
    public void Probe_reports_a_single_link_for_an_ordinary_file()
    {
        using var sandbox = new SandboxDirectory();
        var path = sandbox.CreateFile("ordinary.bin", Large);

        Assert.True(FileIdentityProbe.TryProbe(path, out var identity));
        Assert.Equal(1, identity.LinkCount);
        Assert.True(identity.OnDiskBytes >= 0);
    }

    [Fact]
    public void Fixed_drives_report_plausible_capacity()
    {
        var drives = new DriveCapacityReader().GetFixedDrives();

        Assert.NotEmpty(drives);

        foreach (var drive in drives)
        {
            Assert.True(drive.TotalBytes > 0, drive.Name);
            Assert.InRange(drive.FreeBytes, 0, drive.TotalBytes);
            Assert.InRange(drive.UsedFraction, 0, 1);
        }
    }

    [Fact]
    public void A_path_maps_to_the_drive_it_sits_on()
    {
        using var sandbox = new SandboxDirectory();

        var drive = new DriveCapacityReader().ForPath(sandbox.Root);

        Assert.NotNull(drive);
        Assert.StartsWith(drive!.Name, sandbox.Root, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public void Only_the_disk_holding_the_home_folder_is_reported_on_unix()
    {
        // Snaps, system images and pseudo-filesystems are always full by design
        // and would bury the one disk that matters.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var drives = new DriveCapacityReader().GetFixedDrives();

        var only = Assert.Single(drives);
        Assert.True(home == only.Name.TrimEnd('/') || home.StartsWith(only.Name.TrimEnd('/') + "/") || only.Name == "/",
            $"{only.Name} does not hold {home}.");
    }

    [UnixFact]
    public void The_filesystem_root_holds_a_path_with_no_closer_mount()
    {
        Assert.Equal("/", new DriveCapacityReader().ForPath("/")!.Name);
    }

    [Fact]
    public void An_unusable_path_yields_no_drive_rather_than_throwing()
    {
        var reader = new DriveCapacityReader();

        Assert.Null(reader.ForPath("   "));

        // A relative path is not unusable: it resolves against the current
        // directory, so it correctly maps to whichever drive that is on.
        Assert.NotNull(reader.ForPath("relative/path"));
    }

    private static bool TryCreateHardLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) return RunsCleanly("ln", target, link);

        try
        {
            return CreateHardLinkW(link, target, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool TryCreateSparseFile(string path, long length)
    {
        // ext4, XFS, Btrfs and APFS leave an extended, never-written range
        // unallocated without being asked.
        if (!OperatingSystem.IsWindows())
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            stream.SetLength(length);
            return true;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            using var handle = stream.SafeFileHandle;

            // FSCTL_SET_SPARSE
            if (!DeviceIoControl(handle, 0x000900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                return false;

            stream.SetLength(length);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            return false;
        }
    }

    private static bool RunsCleanly(string program, params string[] arguments)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(program, arguments) { UseShellExecute = false });
            process!.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        Microsoft.Win32.SafeHandles.SafeFileHandle hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);
}
