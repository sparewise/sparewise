using System.Text;

namespace DevStorage.Core.Scanning;

/// <summary>
/// A finished drive map saved to a compact file, so the elevated helper that reads the MFT can
/// hand its result to the window, which never runs as administrator itself. Folders only, in
/// depth-first order: name, bytes of its own files, number of its own files, number of
/// subfolders. No file names are stored.
/// </summary>
public static class FolderTreeFile
{
    private const string Magic = "DSTREE1";

    /// <summary>Where the last map of a drive or folder is kept for next time (shared by the window and the command line).</summary>
    public static string LastMapPath(string root, string? dataFolder = null) =>
        Path.Combine(dataFolder ?? Path.Combine(AppPaths.DataDirectory, "map-history"), "last-maps",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\').ToUpperInvariant())))[..24] + ".dstree");

    /// <summary>The last map of <paramref name="root"/> when it is younger than <paramref name="maxAge"/>, with when it was made; null otherwise.</summary>
    public static (FolderTree Tree, DateTime MadeUtc)? LoadRecent(string root, TimeSpan maxAge, string? dataFolder = null)
    {
        var path = LastMapPath(root, dataFolder);
        try
        {
            if (!File.Exists(path)) return null;
            var made = File.GetLastWriteTimeUtc(path);
            if (DateTime.UtcNow - made > maxAge) return null;
            return (Load(path), made);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Save(FolderTree tree, string path)
    {
        using var stream = File.Create(path);
        using var w = new BinaryWriter(stream, Encoding.UTF8);
        w.Write(Magic);
        w.Write(tree.Root.FullPath);
        w.Write(tree.FolderCount);
        w.Write(tree.DeniedCount);
        w.Write(tree.Elapsed.Ticks);

        var stack = new Stack<FolderNode>([tree.Root]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            w.Write(n == tree.Root ? "" : n.Name);
            w.Write(n.OwnFilesBytes);
            w.Write(n.FileCount - n.Children.Sum(c => c.FileCount));   // its own files, not those beneath
            w.Write(n.Denied);
            w.Write(n.Children.Count);
            for (int i = n.Children.Count - 1; i >= 0; i--) stack.Push(n.Children[i]);
        }
    }

    public static FolderTree Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var r = new BinaryReader(stream, Encoding.UTF8);
        if (r.ReadString() != Magic) throw new InvalidDataException("Not a saved drive map.");
        var rootPath = r.ReadString();
        var folders = r.ReadInt64();
        var denied = r.ReadInt64();
        var elapsed = TimeSpan.FromTicks(r.ReadInt64());

        var root = new FolderNode(rootPath, null);
        root.Top = root;
        var pending = new Stack<(FolderNode Node, int ChildrenLeft)>();
        Read(root);
        void Read(FolderNode node)
        {
            r.ReadString();
            node.OwnFilesBytes = r.ReadInt64();
            node.FileCount = r.ReadInt64();
            node.Denied = r.ReadBoolean();
            pending.Push((node, r.ReadInt32()));
        }

        while (pending.Count > 0)
        {
            var (parent, left) = pending.Pop();
            if (left == 0) continue;
            pending.Push((parent, left - 1));
            var name = PeekName();
            var child = new FolderNode(name, parent);
            child.Top = parent.Parent is null ? child : parent.Top;
            parent._children.Add(child);
            Read(child);
        }

        string PeekName()
        {
            var at = stream.Position;
            var name = r.ReadString();
            stream.Position = at;
            return name;
        }

        FolderTreeBuilder.Total(root);
        return new FolderTree(root, folders, denied, elapsed);
    }
}
