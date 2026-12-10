namespace DevStorage.Core.Cleanup;

/// <summary>
/// Moving a folder that a program still has files open in: move what is not open, leave what is,
/// and put things back without overwriting. Shared by the Recycle Bin path and the undo window so
/// both treat open files the same way.
/// </summary>
public static class FolderMover
{
    /// <summary>True when a program has the file open (no data is read).</summary>
    public static bool IsOpen(string file)
    {
        try { using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) { } return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Moves the contents of <paramref name="from"/> into <paramref name="to"/> (same volume), going into
    /// folders that hold something open. Browsers open cache files so that they can still be renamed;
    /// such a file is checked first and stays. Returns how many items stayed.
    /// </summary>
    public static int MoveWhatCan(string from, string to, int depth = 0)
    {
        var left = 0;
        foreach (var child in Directory.EnumerateFileSystemEntries(from).ToList())
        {
            var target = Path.Combine(to, Path.GetFileName(child));
            var isFolder = Directory.Exists(child) && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0;
            if (!isFolder && IsOpen(child)) { left++; continue; }
            try
            {
                if (isFolder) Directory.Move(child, target); else File.Move(child, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (isFolder && depth < 4) { Directory.CreateDirectory(target); left += MoveWhatCan(child, target, depth + 1); }
                else left++;
            }
        }
        return left;
    }

    /// <summary>
    /// Moves everything in <paramref name="moved"/> back into <paramref name="original"/>, never over
    /// something that is there now (the program may have rebuilt it). Removes emptied folders. Returns
    /// how many items could not go back.
    /// </summary>
    public static int MergeBack(string moved, string original)
    {
        Directory.CreateDirectory(original);
        var conflicts = 0;
        foreach (var child in Directory.EnumerateFileSystemEntries(moved).ToList())
        {
            var target = Path.Combine(original, Path.GetFileName(child));
            if (Directory.Exists(child) && Directory.Exists(target)) conflicts += MergeBack(child, target);
            else if (Directory.Exists(target) || File.Exists(target)) conflicts++;
            else if (Directory.Exists(child)) Directory.Move(child, target);
            else File.Move(child, target);
        }
        if (!Directory.EnumerateFileSystemEntries(moved).Any()) Directory.Delete(moved);
        return conflicts;
    }

    /// <summary>Total file size under a folder, from directory listings only (no file is opened).</summary>
    public static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
                { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }
}
