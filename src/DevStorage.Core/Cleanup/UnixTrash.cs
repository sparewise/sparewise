using System.Globalization;
using System.Text;

namespace DevStorage.Core.Cleanup;

/// <summary>
/// The Trash on Linux (freedesktop.org Trash specification) and macOS.
///
/// Linux: the item is moved to &lt;trash&gt;/files/&lt;name&gt; and described in
/// &lt;trash&gt;/info/&lt;name&gt;.trashinfo, written first as the specification
/// requires, so file managers can restore it. macOS: moved into ~/.Trash, where
/// Finder shows it.
///
/// Same volume only: the move is a rename. Across volumes it would be a copy
/// and delete, so it is refused and the item stays where it is, like a Windows
/// Recycle Bin that declines.
/// </summary>
public static class UnixTrash
{
    public static string DefaultLinuxTrash
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var dataHome = !string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(dataHome, "Trash");
        }
    }

    public static string DefaultMacTrash =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");

    /// <summary>Linux layout: files/ plus info/*.trashinfo. False if it could not be moved.</summary>
    public static bool MoveFreedesktop(string path, string trashRoot, DateTime? nowLocal = null)
    {
        var source = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(source)) return false;

        var files = Path.Combine(trashRoot, "files");
        var info = Path.Combine(trashRoot, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);

        var name = UniqueName(files, info, Path.GetFileName(source));
        var infoPath = Path.Combine(info, name + ".trashinfo");

        // The info file first, created exclusively, as the specification requires.
        var content = "[Trash Info]\n" +
                      $"Path={EncodePath(source)}\n" +
                      $"DeletionDate={(nowLocal ?? DateTime.Now).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n";

        try
        {
            using (var stream = new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write))
                stream.Write(Encoding.UTF8.GetBytes(content));

            Directory.Move(source, Path.Combine(files, name));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Across volumes or denied: nothing moved, so the record goes too.
            try { if (Directory.Exists(source)) File.Delete(infoPath); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    /// <summary>macOS layout: a plain move into ~/.Trash with a unique name.</summary>
    public static bool MoveMac(string path, string trashRoot)
    {
        var source = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        if (!Directory.Exists(source)) return false;

        try
        {
            Directory.CreateDirectory(trashRoot);
            var name = UniqueName(trashRoot, null, Path.GetFileName(source));
            Directory.Move(source, Path.Combine(trashRoot, name));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>"name", then "name 2", "name 3"... not colliding in either folder.</summary>
    internal static string UniqueName(string files, string? info, string name)
    {
        bool Taken(string candidate) =>
            Directory.Exists(Path.Combine(files, candidate)) || File.Exists(Path.Combine(files, candidate)) ||
            (info is not null && File.Exists(Path.Combine(info, candidate + ".trashinfo")));

        if (!Taken(name)) return name;
        for (var i = 2; ; i++)
        {
            var candidate = $"{name} {i}";
            if (!Taken(candidate)) return candidate;
        }
    }

    /// <summary>Percent-encodes a path as the specification's Path key requires, keeping "/".</summary>
    internal static string EncodePath(string path)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(path.Replace('\\', '/')))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '~'))
                builder.Append(c);
            else
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }
}
