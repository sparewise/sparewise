using System.Text;
using System.Text.Json;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core.Cleanup;

public enum HoldState
{
    /// <summary>Intent recorded, move not yet confirmed. Resolved by <see cref="UndoWindow.Recover"/>.</summary>
    Moving,

    /// <summary>In the undo window, restorable.</summary>
    Held
}

/// <summary>One item in the undo window.</summary>
public sealed record HeldItem
{
    public required string Id { get; init; }
    public required string OriginalPath { get; init; }
    public required string HeldPath { get; init; }
    public required string DisplayName { get; init; }
    public required long Bytes { get; init; }
    public required DateTime HeldAtUtc { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }
    public required HoldState State { get; init; }
    public string? RunId { get; init; }

    /// <summary>
    /// Only part was set aside: a program had files open, which stayed where they were. Putting it
    /// back merges into the original folder instead of replacing it.
    /// </summary>
    public bool Partial { get; init; }

    /// <summary>Items left in place because they were open, when <see cref="Partial"/>.</summary>
    public int LeftInUse { get; init; }
}

public sealed record HoldResult(bool Held, HeldItem? Item, string? Error);
/// <summary>A gather in progress: the record (state Moving) and how many items stayed because they were in use.</summary>
public sealed record GatherResult(HeldItem Item, int Left);
/// <summary>Why something could not be put back, so a window can say it in the reader's language.</summary>
public enum RestoreProblem { None, NotFound, CopyMissing, NamesTaken, OriginalRebuilt, FileSystem }

public sealed record RestoreResult(bool Restored, string? Error)
{
    public RestoreProblem Problem { get; init; }
}
public sealed record ReleaseResult(bool Released, string? Error);

/// <summary>
/// Reversible removal: the item is renamed into a holding folder on the same
/// volume, which is instant regardless of size, and can be put back exactly
/// until it expires.
///
/// Research on personal information management found that people who delete
/// more retrieve worse, and recommends soft deletion with a recovery window
/// (Englefield and Beale, "Deletion Considered Harmful", BCS HCI 2025). This is
/// that window.
///
/// Rules:
/// - Same volume only. A cross-volume "move" is a copy and delete: slow, and not
///   atomic. Such items are refused here and left to the Recycle Bin.
/// - The manifest is written before the move, so a crash can always be resolved
///   by <see cref="Recover"/>.
/// - Restore never overwrites. If the tool has recreated the original location,
///   restore refuses and says so.
/// - Expiry recycles and never deletes permanently. If the bin declines, the item
///   stays held.
/// </summary>
public sealed class UndoWindow
{
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(14);

    /// <summary>How long a hold lasts when the caller does not say: the organization's setting (UndoRetentionDays), else 14 days.</summary>
    public static TimeSpan Retention => Engine.ManagedPolicy.Current.UndoRetention ?? DefaultRetention;

    /// <summary>The most the undo window may hold under the organization's setting (UndoMaxGB); null when unlimited.</summary>
    public static long? MaxBytes => Engine.ManagedPolicy.Current.UndoMaxBytes is { } b and > 0 ? b : null;

    private const string ItemsFolder = "items";
    private const string ManifestsFolder = "manifests";

    private readonly string _root;
    private readonly IRecycler _recycler;
    private readonly Func<string, string?> _otherDriveItems;

    /// <param name="otherDriveItems">Where items from another drive are kept, given that drive's root; null when that
    /// drive cannot hold them. Replaceable for tests; by default a hidden folder on each fixed NTFS drive.</param>
    public UndoWindow(string root, IRecycler? recycler = null, Func<string, string?>? otherDriveItems = null)
    {
        _root = Path.GetFullPath(root);
        _recycler = recycler ?? new Recycler();
        _otherDriveItems = otherDriveItems ?? DefaultOtherDriveItems;
    }

    /// <summary>The folder on another drive that keeps this person's items set aside from that drive.</summary>
    public const string OtherDriveFolder = "$Sparewise.undo";

    /// <summary>
    /// Items from a drive other than the one this folder is on stay on their own drive, so setting aside is still a
    /// rename, never a copy: X:\$Sparewise.undo\&lt;user&gt;\items, hidden. Only fixed NTFS drives (never a USB stick or a
    /// network drive, which can go away with the items on it).
    /// </summary>
    public static string? DefaultOtherDriveItems(string driveRoot)
    {
        try
        {
            var drive = new DriveInfo(driveRoot);
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                return null;
            var user = string.Concat(Environment.UserName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
            return user.Length == 0 ? null : Path.Combine(drive.RootDirectory.FullName, OtherDriveFolder, user, ItemsFolder);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private string MainItems => Path.Combine(_root, ItemsFolder);

    /// <summary>Whether an item at <paramref name="path"/> can be set aside by a rename: on the undo folder's drive, or a fixed NTFS drive with its own.</summary>
    public static bool CanHoldFrom(string path, string undoRoot)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return string.Equals(root, Path.GetPathRoot(Path.GetFullPath(undoRoot)), StringComparison.OrdinalIgnoreCase) ||
               (root is { Length: > 0 } && DefaultOtherDriveItems(root) is not null);
    }

    /// <summary>Where an item from <paramref name="source"/> is kept: this folder for its own drive, else that drive's own.</summary>
    private string? ItemsFor(string source) =>
        SameVolume(source, _root) ? MainItems
        : Path.GetPathRoot(source) is { Length: > 0 } drive && _otherDriveItems(drive) is { } other ? Path.GetFullPath(other) : null;

    /// <summary>True for a path inside one of the folders that keep set-aside items, and nowhere else.</summary>
    private bool IsHeldPlace(string path)
    {
        if (IsWithin(path, MainItems)) return true;
        return Path.GetPathRoot(path) is { Length: > 0 } drive && !SameVolume(path, _root) &&
               _otherDriveItems(drive) is { } other && IsWithin(path, other);
    }

    /// <summary>Creates a folder for items on another drive and hides its top folder; nothing for this folder's own drive.</summary>
    private void PrepareItems(string items)
    {
        Directory.CreateDirectory(items);
        if (IsWithin(items, MainItems)) return;
        try
        {
            var top = new DirectoryInfo(Path.Combine(Path.GetPathRoot(items)!, OtherDriveFolder));
            if (top.Exists && (top.Attributes & FileAttributes.Hidden) == 0) top.Attributes |= FileAttributes.Hidden;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static string DefaultRoot => Path.Combine(AppPaths.DataDirectory, "undo");

    /// <param name="bytes">The size the plan expected; kept for callers, but the record carries the size measured after the move.</param>
    public HoldResult Hold(string path, string displayName, long bytes, TimeSpan? retention = null,
        string? runId = null, DateTime? nowUtc = null)
    {
        var source = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

        if (!Directory.Exists(source))
            return new HoldResult(false, null, "It is no longer there.");

        // A junction or symbolic link: moving it sets aside the link, not what it points at, so the row would
        // claim gigabytes the window does not hold. Every removal rule refuses a link; so does this.
        if (IsReparsePoint(source))
            return new HoldResult(false, null, "It is a link to another folder, so it is left alone; what it points at is never touched.");

        if (ItemsFor(source) is not { } items)
            return new HoldResult(false, null, "It is on a drive that cannot keep set-aside items (removable or network), so it cannot be set aside for undo.");

        // Never hold the undo folder itself, or anything that contains it.
        if (IsWithin(_root, source) || IsWithin(source, _root) || IsWithin(items, source) || IsWithin(source, items))
            return new HoldResult(false, null, "That path overlaps the undo folder.");

        var now = nowUtc ?? DateTime.UtcNow;
        var id = Guid.NewGuid().ToString("N");
        var item = new HeldItem
        {
            Id = id,
            OriginalPath = source,
            HeldPath = Path.Combine(items, id),
            DisplayName = displayName,
            Bytes = bytes,
            HeldAtUtc = now,
            ExpiresAtUtc = now + (retention ?? Retention),
            State = HoldState.Moving,
            RunId = runId
        };

        try
        {
            PrepareItems(items);
            Directory.CreateDirectory(Path.Combine(_root, ManifestsFolder));

            WriteManifest(item);                          // intent first
            Directory.Move(source, item.HeldPath);        // same-volume rename
            // Measured now, from the held folder's listing: the plan's figure is from scan time, and the folder
            // may have grown or shrunk since. The row must say what the window really holds.
            item = item with { State = HoldState.Held, Bytes = FolderMover.SizeOf(item.HeldPath) };
            WriteManifest(item);                          // then confirmation

            AppLog.Info($"Held '{source}' in the undo window as {id}");
            return new HoldResult(true, item, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The whole folder could not move, most often because a program has a file open in it.
            // Set aside what is not open, as the Recycle Bin path does; the open files stay.
            if (Directory.Exists(source) && !Directory.Exists(item.HeldPath) && HoldWhatCan(item) is { } partial)
                return partial;

            // Nothing is held (no held folder, or an empty one), so the intent is dropped: a record must only
            // ever stand for files that are really in the window.
            if (!Directory.Exists(item.HeldPath) || !Directory.EnumerateFiles(item.HeldPath, "*", SearchOption.AllDirectories).Any())
            {
                try { if (Directory.Exists(item.HeldPath)) Directory.Delete(item.HeldPath, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                TryDelete(ManifestPath(id));
            }

            AppLog.Warn($"Could not hold '{source}': {ex.Message}");
            return new HoldResult(false, null, ex.Message);
        }
    }

    /// <summary>
    /// Sets aside some files inside a folder (the unused part of a cache), keeping their places relative to it,
    /// so putting them back merges each into the folder where it was and never over a file there now. A file a
    /// program has open stays where it is. Same volume only; each move is a rename.
    /// </summary>
    public HoldResult HoldFiles(string folder, IReadOnlyList<string> files, string displayName,
        TimeSpan? retention = null, string? runId = null, DateTime? nowUtc = null)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(root)) return new HoldResult(false, null, "It is no longer there.");
        if (ItemsFor(root) is not { } items) return new HoldResult(false, null, "It is on a drive that cannot keep set-aside items (removable or network), so it cannot be set aside for undo.");
        if (IsWithin(_root, root) || IsWithin(root, _root) || IsWithin(items, root) || IsWithin(root, items)) return new HoldResult(false, null, "That path overlaps the undo folder.");

        var now = nowUtc ?? DateTime.UtcNow;
        var id = Guid.NewGuid().ToString("N");
        var item = new HeldItem
        {
            Id = id, OriginalPath = root, HeldPath = Path.Combine(items, id), DisplayName = displayName,
            Bytes = 0, HeldAtUtc = now, ExpiresAtUtc = now + (retention ?? Retention), State = HoldState.Moving,
            RunId = runId, Partial = true
        };
        PrepareItems(items);
        Directory.CreateDirectory(item.HeldPath);
        Directory.CreateDirectory(Path.Combine(_root, ManifestsFolder));
        WriteManifest(item);   // intent first, so a crash can be recovered

        long moved = 0;
        var left = 0;
        foreach (var file in files)
        {
            var full = Path.GetFullPath(file);
            if (!IsWithin(full, root) || !File.Exists(full)) continue;
            var target = Path.Combine(item.HeldPath, Path.GetRelativePath(root, full));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var bytes = new FileInfo(full).Length;
                File.Move(full, target);
                moved += bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left++; }
        }

        if (moved == 0)
        {
            TryDelete(ManifestPath(id));
            try { Directory.Delete(item.HeldPath, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new HoldResult(false, null, "Nothing could be set aside; the files are in use.");
        }

        var held = item with { State = HoldState.Held, Bytes = moved, LeftInUse = left };
        WriteManifest(held);
        AppLog.Info($"Held {moved} bytes of files from '{root}' as {id}; {left} in use were left");
        return new HoldResult(true, held, null);
    }

    /// <summary>
    /// Gathers what is not in use from <paramref name="folder"/> into one folder inside the undo window, so the
    /// Recycle Bin can then be asked to take it as one item. The record is written before anything moves: if
    /// the process dies between the gathering and the bin, <see cref="Recover"/> finds the record and settles the
    /// gathered files as a partial hold the person can put back, instead of leaving them in a folder nothing
    /// tracks. Returns null when nothing could be gathered (the folder is left as it was). Same volume only.
    /// The caller finishes with <see cref="EndGather"/>.
    /// </summary>
    public GatherResult? BeginGather(string folder, string displayName, string? runId = null, DateTime? nowUtc = null)
    {
        var source = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(source) || ItemsFor(source) is not { } items ||
            IsWithin(_root, source) || IsWithin(source, _root) || IsWithin(items, source) || IsWithin(source, items)) return null;

        var now = nowUtc ?? DateTime.UtcNow;
        var id = Guid.NewGuid().ToString("N");
        var item = new HeldItem
        {
            Id = id, OriginalPath = source,
            // Named like the folder it came from, so the Recycle Bin shows "npm cache (cleaned ...)", not an id.
            HeldPath = Path.Combine(items, id, $"{Path.GetFileName(source)} (cleaned {now.ToLocalTime():yyyy-MM-dd HHmmss})"),
            DisplayName = displayName, Bytes = 0, HeldAtUtc = now, ExpiresAtUtc = now + DefaultRetention,
            State = HoldState.Moving, RunId = runId, Partial = true
        };

        try
        {
            PrepareItems(items);
            Directory.CreateDirectory(item.HeldPath);
            Directory.CreateDirectory(Path.Combine(_root, ManifestsFolder));
            WriteManifest(item);                                            // intent first
            var left = FolderMover.MoveWhatCan(source, item.HeldPath);
            if (!Directory.EnumerateFileSystemEntries(item.HeldPath).Any())
            {
                DropGather(item);
                return null;
            }
            return new GatherResult(item with { Bytes = FolderMover.SizeOf(item.HeldPath) }, left);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not gather '{source}' for the Recycle Bin: {ex.Message}");
            EndGather(item, recycled: false);
            return null;
        }
    }

    /// <summary>
    /// Ends a gather begun with <see cref="BeginGather"/>. Recycled: the record goes. Not recycled: everything
    /// is put back where it was; anything that cannot go back (the program made a file with the same name
    /// meanwhile) stays in the window and is recorded as a partial hold, so it is never left untracked.
    /// </summary>
    public void EndGather(HeldItem item, bool recycled)
    {
        if (recycled && !Directory.Exists(item.HeldPath)) { DropGather(item); return; }

        try { if (Directory.Exists(item.HeldPath)) FolderMover.MergeBack(item.HeldPath, item.OriginalPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn($"Could not put back gathered files of '{item.OriginalPath}': {ex.Message}"); }

        if (!Directory.Exists(item.HeldPath) || !Directory.EnumerateFileSystemEntries(item.HeldPath).Any())
        {
            DropGather(item);
            return;
        }

        var kept = item with { State = HoldState.Held, Partial = true, Bytes = FolderMover.SizeOf(item.HeldPath) };
        WriteManifest(kept);
        AppLog.Warn($"Gathered files of '{item.OriginalPath}' could not all go back; {kept.Bytes} bytes stay in the undo window as {item.Id}");
    }

    /// <summary>Removes a gather's record and its empty folders; never anything with content.</summary>
    private void DropGather(HeldItem item)
    {
        try { if (Directory.Exists(item.HeldPath) && !Directory.EnumerateFileSystemEntries(item.HeldPath).Any()) Directory.Delete(item.HeldPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        TryRemoveEmptyParent(item.HeldPath);
        TryDelete(ManifestPath(item.Id));
    }

    /// <summary>A gather's held path sits in its own folder under items; that folder goes once it is empty.</summary>
    private void TryRemoveEmptyParent(string heldPath)
    {
        try
        {
            var parent = Path.GetDirectoryName(heldPath);
            if (parent is null || !IsHeldPlace(parent)) return;
            var items = IsWithin(parent, MainItems) ? MainItems : _otherDriveItems(Path.GetPathRoot(parent)!)!;
            if (IsWithin(items, parent)) return;
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private HoldResult? HoldWhatCan(HeldItem item)
    {
        try
        {
            Directory.CreateDirectory(item.HeldPath);
            var left = FolderMover.MoveWhatCan(item.OriginalPath, item.HeldPath);
            var moved = FolderMover.SizeOf(item.HeldPath);
            if (!Directory.EnumerateFileSystemEntries(item.HeldPath).Any())
            {
                Directory.Delete(item.HeldPath);
                return null;
            }
            var held = item with { State = HoldState.Held, Bytes = moved, Partial = true, LeftInUse = left };
            WriteManifest(held);
            AppLog.Info($"Held part of '{item.OriginalPath}' ({moved} bytes); {left} item(s) in use were left");
            return new HoldResult(true, held, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Whatever moved is put back so nothing is half-held without a record.
            try { if (Directory.Exists(item.HeldPath)) FolderMover.MergeBack(item.HeldPath, item.OriginalPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Warn($"Could not put back part of '{item.OriginalPath}': {e.Message}"); }

            if (!Directory.Exists(item.HeldPath)) return null;
            if (!Directory.EnumerateFiles(item.HeldPath, "*", SearchOption.AllDirectories).Any())
            {
                // Only empty folders stayed: nothing is held, so nothing is recorded.
                try { Directory.Delete(item.HeldPath, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                TryDelete(ManifestPath(item.Id));
                return null;
            }

            // Some files could not go back (the folder refused them, or the program has made new ones with the
            // same names). They are in the window, so the record says so now, as a partial hold that can be put
            // back later; a record left at "Moving" would have claimed a move that never finished, and a
            // failure result would have hidden files that really did leave the folder.
            var kept = item with
            {
                State = HoldState.Held, Partial = true, Bytes = FolderMover.SizeOf(item.HeldPath),
                LeftInUse = CountEntries(item.OriginalPath)
            };
            WriteManifest(kept);
            AppLog.Warn($"Held part of '{item.OriginalPath}' ({kept.Bytes} bytes) after a failure ({ex.Message}); the rest stayed in place");
            return new HoldResult(true, kept, null);
        }
    }

    private static int CountEntries(string folder)
    {
        try { return Directory.EnumerateFileSystemEntries(folder).Count(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    public RestoreResult Restore(string id)
    {
        var item = List().FirstOrDefault(i => i.Id == id);
        if (item is null) return new RestoreResult(false, "Nothing with that id is set aside.") { Problem = RestoreProblem.NotFound };

        if (item.State != HoldState.Held || !Directory.Exists(item.HeldPath))
            return new RestoreResult(false, "The set-aside copy is missing.") { Problem = RestoreProblem.CopyMissing };

        // A partial hold left the open files in the original folder, so it is merged back into it,
        // never over anything that is there now.
        if (item.Partial && Directory.Exists(item.OriginalPath))
        {
            try
            {
                var conflicts = FolderMover.MergeBack(item.HeldPath, item.OriginalPath);
                if (conflicts > 0)
                    return new RestoreResult(false,
                        $"{conflicts} item(s) were not put back because the program has made new ones with the same names. Nothing was overwritten.")
                    { Problem = RestoreProblem.NamesTaken };
                TryDelete(ManifestPath(id));
                TryRemoveEmptyParent(item.HeldPath);
                AppLog.Info($"Restored '{item.OriginalPath}' from the undo window (merged)");
                return new RestoreResult(true, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new RestoreResult(false, ex.Message) { Problem = RestoreProblem.FileSystem };
            }
        }

        if (Directory.Exists(item.OriginalPath) || File.Exists(item.OriginalPath))
            return new RestoreResult(false,
                "The original location has new content (the tool has probably rebuilt it). Nothing was overwritten.")
            { Problem = RestoreProblem.OriginalRebuilt };

        try
        {
            var parent = Path.GetDirectoryName(item.OriginalPath);
            if (parent is not null) Directory.CreateDirectory(parent);

            Directory.Move(item.HeldPath, item.OriginalPath);
            TryDelete(ManifestPath(id));
            TryRemoveEmptyParent(item.HeldPath);

            AppLog.Info($"Restored '{item.OriginalPath}' from the undo window");
            return new RestoreResult(true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new RestoreResult(false, ex.Message) { Problem = RestoreProblem.FileSystem };
        }
    }

    /// <summary>
    /// Permanently deletes one held item, returning its space. The only permanent
    /// deletion anywhere in this tool, and only reachable through an explicit,
    /// person-confirmed release (never unattended, never from an agent), for
    /// items that have already sat in the undo window.
    ///
    /// Needed because the Recycle Bin refuses items larger than its quota; without
    /// release, a large expired hold would keep its space forever.
    /// </summary>
    public ReleaseResult Release(string id)
    {
        var item = List().FirstOrDefault(i => i.Id == id);
        if (item is null) return new ReleaseResult(false, "Nothing with that id is set aside.");

        // ReadManifest only returns items whose held path is inside our folder;
        // checked again here because this is the one irreversible operation.
        if (!IsHeldPlace(item.HeldPath))
            return new ReleaseResult(false, "That item is not inside the set-aside folder.");

        try
        {
            if (Directory.Exists(item.HeldPath)) SafeTreeDelete.Delete(item.HeldPath);
            TryDelete(ManifestPath(id));
            TryRemoveEmptyParent(item.HeldPath);
            AppLog.Info($"Released '{item.OriginalPath}' ({item.Bytes} bytes) permanently, by request");
            return new ReleaseResult(true, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ReleaseResult(false, ex.Message);
        }
    }

    /// <summary>
    /// When Sparewise is uninstalled: every set-aside item goes back where it was, and one that cannot (the program
    /// already made a new one there) goes to the Recycle Bin, so nothing is left behind in Sparewise's own folder.
    /// Returns (put back, to the bin, left).
    /// </summary>
    public (int Back, int Recycled, int Left) EmptyForUninstall()
    {
        int back = 0, recycled = 0, left = 0;
        try { Recover(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var item in List().Where(i => i.State == HoldState.Held))
        {
            if (Restore(item.Id).Restored) back++;
            else if (ToRecycleBin(item.Id)) recycled++;
            else left++;
        }
        return (back, recycled, left);
    }

    /// <summary>
    /// Moves one held item on to the Recycle Bin now, as expiry would later: the person chose not to wait. Never
    /// permanent; when the bin refuses, it stays set aside and can still be put back.
    /// </summary>
    public bool ToRecycleBin(string id)
    {
        var item = List().FirstOrDefault(i => i.Id == id && i.State == HoldState.Held);
        if (item is null || !IsHeldPlace(item.HeldPath)) return false;
        if (!Directory.Exists(item.HeldPath)) { TryDelete(ManifestPath(item.Id)); return true; }
        if (!_recycler.TryRecycle(item.HeldPath)) return false;
        TryDelete(ManifestPath(item.Id));
        TryRemoveEmptyParent(item.HeldPath);
        AppLog.Info($"Moved set-aside '{item.OriginalPath}' ({item.Bytes} bytes) to the Recycle Bin, by request");
        return true;
    }

    /// <summary>
    /// Recycles held items past their expiry, then, when the window may hold at most
    /// <paramref name="maxBytes"/> (the organization's setting when not given), the oldest
    /// items until it fits. Returns how many went to the bin. Never deletes permanently.
    /// </summary>
    public int Expire(DateTime? nowUtc = null, long? maxBytes = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var recycled = 0;
        maxBytes ??= MaxBytes;

        var held = List().Where(i => i.State == HoldState.Held).OrderBy(i => i.HeldAtUtc).ToList();
        var due = held.Where(i => i.ExpiresAtUtc <= now).ToList();
        if (maxBytes is { } max)
        {
            var total = held.Except(due).Sum(i => i.Bytes);
            foreach (var oldest in held.Except(due).ToList())
            {
                if (total <= max) break;
                due.Add(oldest);
                total -= oldest.Bytes;
            }
        }

        foreach (var item in due)
        {
            if (!Directory.Exists(item.HeldPath))
            {
                TryDelete(ManifestPath(item.Id));
                continue;
            }

            if (_recycler.TryRecycle(item.HeldPath))
            {
                TryDelete(ManifestPath(item.Id));
                TryRemoveEmptyParent(item.HeldPath);
                recycled++;
            }
            else
            {
                // Never permanent. It stays held and restorable.
                AppLog.Warn($"Recycle Bin declined expired item {item.Id}; kept in the undo window");
            }
        }

        return recycled;
    }

    /// <summary>
    /// Resolves moves interrupted by a crash: if the held copy exists, the move
    /// happened; if only the source exists, it did not.
    /// </summary>
    public void Recover()
    {
        foreach (var item in List().Where(i => i.State == HoldState.Moving))
        {
            // The original still there means a partial hold was interrupted: record it as partial so
            // putting it back merges instead of refusing. If no file reached the window, nothing is held,
            // and a row saying otherwise (with nothing to put back) is not written.
            if (Directory.Exists(item.HeldPath) && Directory.Exists(item.OriginalPath)
                && !Directory.EnumerateFiles(item.HeldPath, "*", SearchOption.AllDirectories).Any())
            {
                try { Directory.Delete(item.HeldPath, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                TryRemoveEmptyParent(item.HeldPath);
                TryDelete(ManifestPath(item.Id));
            }
            else if (Directory.Exists(item.HeldPath))
                WriteManifest(Directory.Exists(item.OriginalPath)
                    ? item with { State = HoldState.Held, Partial = true, Bytes = FolderMover.SizeOf(item.HeldPath) }
                    : item with { State = HoldState.Held });
            else
                TryDelete(ManifestPath(item.Id));
        }
    }

    public IReadOnlyList<HeldItem> List()
    {
        var folder = Path.Combine(_root, ManifestsFolder);
        if (!Directory.Exists(folder)) return [];

        var items = new List<HeldItem>();

        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (ReadManifest(file) is { } item) items.Add(item);
        }

        return items.OrderBy(i => i.HeldAtUtc).ToList();
    }

    private string ManifestPath(string id) => Path.Combine(_root, ManifestsFolder, id + ".json");

    private void WriteManifest(HeldItem item)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("id", item.Id);
            json.WriteString("originalPath", item.OriginalPath);
            json.WriteString("heldPath", item.HeldPath);
            json.WriteString("displayName", item.DisplayName);
            json.WriteNumber("bytes", item.Bytes);
            json.WriteString("heldAtUtc", item.HeldAtUtc);
            json.WriteString("expiresAtUtc", item.ExpiresAtUtc);
            json.WriteString("state", item.State.ToString());
            if (item.RunId is not null) json.WriteString("runId", item.RunId);
            if (item.Partial) { json.WriteBoolean("partial", true); json.WriteNumber("leftInUse", item.LeftInUse); }
            json.WriteEndObject();
        }

        // Written to a temporary name and swapped in, so a crash never leaves a
        // half-written manifest.
        var target = ManifestPath(item.Id);
        var temporary = target + ".tmp";
        File.WriteAllBytes(temporary, buffer.ToArray());
        File.Move(temporary, target, overwrite: true);
    }

    private HeldItem? ReadManifest(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(OwnDataFile.ReadText(file));
            var root = document.RootElement;

            var item = new HeldItem
            {
                Id = root.GetProperty("id").GetString()!,
                OriginalPath = root.GetProperty("originalPath").GetString()!,
                HeldPath = root.GetProperty("heldPath").GetString()!,
                DisplayName = root.GetProperty("displayName").GetString()!,
                Bytes = root.GetProperty("bytes").GetInt64(),
                HeldAtUtc = root.GetProperty("heldAtUtc").GetDateTime().ToUniversalTime(),
                ExpiresAtUtc = root.GetProperty("expiresAtUtc").GetDateTime().ToUniversalTime(),
                State = Enum.Parse<HoldState>(root.GetProperty("state").GetString()!),
                RunId = root.TryGetProperty("runId", out var run) ? run.GetString() : null,
                Partial = root.TryGetProperty("partial", out var partial) && partial.GetBoolean(),
                LeftInUse = root.TryGetProperty("leftInUse", out var leftInUse) ? leftInUse.GetInt32() : 0
            };

            // A manifest pointing outside our folder is not ours to act on.
            return IsHeldPlace(item.HeldPath) ? item : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException
                                      or InvalidOperationException or FormatException or ArgumentException)
        {
            AppLog.Warn($"Ignored unreadable undo manifest '{file}': {ex.Message}");
            return null;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or below it.</summary>
    private static bool IsWithin(string path, string folder)
    {
        var p = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return p.StartsWith(f, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
