using System.Text;

namespace DevStorage.Core;

/// <summary>
/// Reads files this tool wrote itself: undo manifests, saved plans, the policy.
///
/// Everything else in Core must read through AccessTimePreservingFile, because a
/// plain read updates the access time this tool reports as "last used". These
/// files are ours, not the user's, so their access times carry no meaning, and
/// routing them through here keeps that exception in one visible place.
/// </summary>
public static class OwnDataFile
{
    public static string ReadText(string path) => File.ReadAllText(path, Encoding.UTF8);

    /// <summary>A read stream over one of the tool's own binary files (a file-table snapshot).</summary>
    public static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    /// <summary>
    /// Writes one of our own small files so that a reader never sees it half-written: the text goes to a
    /// temporary name beside it and is swapped in with one rename. Two copies of the app (the window and the
    /// notification-area copy) share these files, and a crash or a concurrent read mid-write otherwise leaves
    /// a torn file that reads as something the person never chose.
    /// </summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
