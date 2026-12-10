using System.Text;

namespace DevStorage.Core.Analysis;

/// <summary>
/// The program a Windows shortcut (.lnk) points at, read from the file's own LinkInfo block as the
/// published Shell Link format describes it. No shell or COM call; only a local base path is read.
/// </summary>
public static class ShortcutTarget
{
    private const int HeaderSize = 0x4C;

    /// <summary>The full target path, or null when the file is not a shortcut to a local path.</summary>
    public static string? Read(string lnkPath)
    {
        try
        {
            var info = new FileInfo(lnkPath);
            if (!info.Exists || info.Length > 1 << 20) return null;
            // Read without moving the shortcut's own last-access date.
            using var stream = Scanning.AccessTimePreservingFile.OpenRead(lnkPath);
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            return Parse(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string? Parse(byte[] d)
    {
        if (d.Length < HeaderSize || BitConverter.ToInt32(d, 0) != HeaderSize) return null;
        var flags = BitConverter.ToUInt32(d, 0x14);
        var pos = HeaderSize;
        if ((flags & 0x1) != 0)                                   // HasLinkTargetIDList
        {
            if (pos + 2 > d.Length) return null;
            pos += 2 + BitConverter.ToUInt16(d, pos);
        }
        if ((flags & 0x2) == 0 || pos + 0x1C > d.Length) return null;   // HasLinkInfo

        var linkInfoSize = BitConverter.ToInt32(d, pos);
        var linkInfoHeader = BitConverter.ToInt32(d, pos + 4);
        var linkInfoFlags = BitConverter.ToUInt32(d, pos + 8);
        if (linkInfoSize <= 0 || pos + linkInfoSize > d.Length || (linkInfoFlags & 0x1) == 0) return null;  // VolumeIDAndLocalBasePath

        string? path = null;
        if (linkInfoHeader >= 0x24 && pos + 0x20 <= d.Length)
        {
            var uni = BitConverter.ToInt32(d, pos + 0x1C);
            if (uni > 0 && uni < linkInfoSize) path = ReadZ(d, pos + uni, pos + linkInfoSize, Encoding.Unicode, 2);
        }
        if (path is null)
        {
            var ansi = BitConverter.ToInt32(d, pos + 0x10);
            if (ansi > 0 && ansi < linkInfoSize) path = ReadZ(d, pos + ansi, pos + linkInfoSize, Encoding.Default, 1);
        }
        return path is not null && Path.IsPathFullyQualified(path) ? path : null;
    }

    private static string? ReadZ(byte[] d, int start, int end, Encoding encoding, int width)
    {
        for (var i = start; i + width <= end; i += width)
            if (d[i] == 0 && (width == 1 || d[i + 1] == 0))
                return i == start ? null : encoding.GetString(d, start, i - start);
        return null;
    }
}
