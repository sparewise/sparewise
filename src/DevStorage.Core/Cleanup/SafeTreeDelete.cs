namespace DevStorage.Core.Cleanup;

/// <summary>
/// Deletes a directory tree without ever entering a link.
///
/// Directory.Delete(recursive) does not follow junctions either, but on a
/// junction it first tries to unmount it as a volume mount point, which an
/// ordinary user may not do; it then removes the link anyway and still throws
/// "access denied", leaving the delete half done. Removing each link as a link
/// (a non-recursive delete of the link itself) first avoids that, and makes the
/// rule explicit: whatever a link points at is never touched.
/// </summary>
public static class SafeTreeDelete
{
    public static void Delete(string path)
    {
        var root = new DirectoryInfo(path);
        if (!root.Exists) return;

        if (root.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            root.Delete();              // the link only
            return;
        }

        foreach (var entry in root.EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // A link to a directory or a file: remove the link, never the target.
                if (entry is DirectoryInfo linkDir) linkDir.Delete();
                else entry.Delete();
                continue;
            }

            if (entry is DirectoryInfo dir)
            {
                Delete(dir.FullName);
                continue;
            }

            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                entry.Attributes &= ~FileAttributes.ReadOnly;

            entry.Delete();
        }

        root.Delete();
    }
}
