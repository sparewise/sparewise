using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Drive maps that never keep anyone waiting, whatever their rights:
/// - Everyone: the last map is shown the moment the page opens, with its age, and a new map is
///   one click away (the folder walk, which needs no rights).
/// - Running as administrator: maps read the drive's file table directly, in seconds.
/// - An account that can approve an administrator prompt: an extra "Fast map" button runs the
///   file-table reader through the command-line helper; the window itself never runs elevated.
///   Declining the prompt, or any failure, maps the usual way instead.
/// - An account that cannot become administrator never sees that button.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where finished maps are kept for instant reopening.</summary>
    public string SavedMapsFolder => Path.Combine(MapHistoryFolder, "last-maps");   // beside the map history, so tests that move one move both

    /// <summary>Where the elevated helper keeps file-table snapshots; the map's file index is read from there.</summary>
    public string MftSnapshotFolder { get; init; } = MftReader.DefaultSnapshotFolder;

    /// <summary>The account's rights; replaceable for tests.</summary>
    public Func<AdminRights> Rights { get; init; } = ReadRights;

    public enum AdminRights { None, CanAsk, Elevated }

    private bool IsElevated() => Rights() == AdminRights.Elevated;

    /// <summary>The fast button: only for accounts that can approve the prompt, with the helper present.</summary>
    public bool CanOfferFastMap => Rights() == AdminRights.CanAsk && File.Exists(CliPath);

    /// <summary>The file table can be read for local NTFS disks only.</summary>
    private static bool MftReady(string root)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
            return drive.IsReady && drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The file-table map in this process (already elevated), with its snapshot brought up to date from the
    /// change journal and every file kept for search; null on any failure, so the walk runs instead.
    /// </summary>
    private static async Task<FastMapResult?> TryMftAsync(string root)
    {
        try
        {
            return await Task.Run(() => MftReader.MapFast(root, indexFilesUpTo: DevStorage.Core.Analysis.FileIndex.DefaultMaxFiles));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            AppLog.Warn($"Reading the file table of {root} failed; mapping folder by folder instead: {ex.Message}");
            return null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanMapDrive))]
    private async Task FastMapAsync()
    {
        var root = SelectedMapDrive;
        if (string.IsNullOrEmpty(root)) return;
        if (!MftReady(root))
        {
            DriveMapStatus = Localizer.T("Fast map works on this PC's own NTFS drives; mapping the usual way.");
            await MapDriveCommand.ExecuteAsync(null);
            return;
        }

        IsMappingDrive = true;
        DriveMapStatus = Localizer.T("Waiting for administrator permission...");
        var file = Path.Combine(Path.GetTempPath(), "devstorage-map-" + Guid.NewGuid().ToString("N") + ".dstree");
        FolderTree? tree = null;
        string? note = null;
        try
        {
            // "C:\." rather than "C:\": a backslash before a closing quote would escape the quote.
            var target = root.TrimEnd('\\') + "\\.";
            // --fast keeps the drive's snapshot (with every file's name, size and dates) current from the change
            // journal; --mft makes a failure end with an error rather than a slow walk in the helper.
            ReleaseFileIndex("a new map was started");
            var asked = DateTime.UtcNow.AddSeconds(-2);
            var ran = await RunElevated(CliPath, $"map \"{target}\" --fast --mft --save \"{file}\"");
            if (ran == true && File.Exists(file))
            {
                tree = await Task.Run(() => FolderTreeFile.Load(file));
                // The snapshot the helper just wrote gives the file index without administrator rights.
                if (MftReader.SnapshotTimeUtc(root, MftSnapshotFolder) >= asked)
                    KeepFileIndex(await Task.Run(() => MftReader.FilesFromSnapshot(root, MftSnapshotFolder)));
            }
            else if (ran is null && await Task.Run(() => MftReader.TreeFromSnapshot(root, MftSnapshotFolder)) is { } saved &&
                     MftReader.SnapshotTimeUtc(root, MftSnapshotFolder) is { } at)
            {
                // Declined: the drive as of the last fast map, in seconds, instead of half a minute of walking.
                tree = saved;
                KeepFileIndex(await Task.Run(() => MftReader.FilesFromSnapshot(root, MftSnapshotFolder)));
                note = Localizer.F("Administrator permission was not given, so this is the drive as of your fast map of {0}; files changed since are not shown. Choose Map for a fresh one.", at.ToLocalTime().ToString("g"));
            }
            else note = ran is null
                ? Localizer.T("Administrator permission was not given, so the drive was mapped the usual way.")
                : Localizer.T("The fast map did not work here, so the drive was mapped the usual way.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Error("Fast map failed", ex);
            note = Localizer.T("The fast map did not work here, so the drive was mapped the usual way.");
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            IsMappingDrive = false;
        }

        if (tree is not null) { ShowMap(tree, note); return; }
        await MapDriveCommand.ExecuteAsync(null);
        DriveMapStatus += " " + note;
    }

    /// <summary>Saved maps are named after the folder they map.</summary>
    private string SavedMapPath(string root) => FolderTreeFile.LastMapPath(root, MapHistoryFolder);

    private void SaveMapForNextTime(FolderTree tree)
    {
        try
        {
            Directory.CreateDirectory(SavedMapsFolder);
            FolderTreeFile.Save(tree, SavedMapPath(tree.Root.FullPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Could not keep the map for next time: " + ex.Message);
        }
    }

    /// <summary>
    /// On opening the page: the last map of the chosen drive, at once, with how old it is.
    /// Nothing is measured; choose Map for a fresh one.
    /// </summary>
    private async Task ShowLastMapAsync()
    {
        if (HasDriveMap || IsMappingDrive || SelectedMapDrive is not { Length: > 0 } root) return;
        var path = SavedMapPath(root);
        if (!File.Exists(path)) return;
        try
        {
            var tree = await Task.Run(() => FolderTreeFile.Load(path));
            if (HasDriveMap || IsMappingDrive) return;   // a fresh map arrived meanwhile
            ReleaseFileIndex("an earlier map was shown");   // a saved map keeps folders only: search lists the folder
            DriveTrail.Clear();
            OpenFolder(tree.Root);
            HasDriveMap = true;
            DriveMapStatus = Localizer.F("Your map from {0}: {1}. Choose Map for a fresh one.",
                File.GetLastWriteTime(path).ToString("g"), LocationRowViewModel.FormatSize(tree.Root.Bytes));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException)
        {
            AppLog.Warn("The saved map could not be read: " + ex.Message);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Whether this app runs elevated, runs limited by an account that can approve the prompt
    /// (an administrator with UAC on), or runs as a standard user who cannot.
    /// </summary>
    private static AdminRights ReadRights()
    {
        try
        {
            if (!OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle, 0x0008 /* TOKEN_QUERY */, out var token)) return AdminRights.None;
            try
            {
                if (!GetTokenInformation(token, 18 /* TokenElevationType */, out var type, sizeof(int), out _)) return AdminRights.None;
                return type switch
                {
                    2 => AdminRights.Elevated,   // full token
                    3 => AdminRights.CanAsk,     // an administrator's limited token
                    _ => new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                             .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) ? AdminRights.Elevated : AdminRights.None
                };
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or DllNotFoundException)
        {
            return AdminRights.None;
        }
    }
}
