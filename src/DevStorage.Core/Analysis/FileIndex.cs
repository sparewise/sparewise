namespace DevStorage.Core.Analysis;

/// <summary>
/// Every file a drive map saw, kept compactly in memory so the map's search and file-type
/// breakdown answer in well under a second instead of listing the folder again.
///
/// Struct-of-arrays: per file a folder number (4 bytes), a name as an offset and length into one
/// shared character pool (6 bytes + 2 per character), size, last write and last access (24 bytes).
/// A folder's full path is stored once for all its files. About 60-80 bytes per file for typical
/// names, so 3 million files stay under about 250 MB; past <see cref="DefaultMaxFiles"/> the index
/// gives up (<see cref="Builder.Overflowed"/>) and the search lists the folder as before.
///
/// Built from what the map already read (folder listings or the drive's file table): no file is
/// opened, so no last-access date changes. The rules match <see cref="FileTypes.Walk"/>: links and
/// junctions are not followed, cloud-only files are left out.
/// </summary>
public sealed class FileIndex
{
    /// <summary>Past this many files the index is not kept; the walk is used instead.</summary>
    public const int DefaultMaxFiles = 3_000_000;

    private readonly string[] _folders;
    private readonly int[] _folder;
    private readonly int[] _nameStart;
    private readonly ushort[] _nameLength;
    private readonly char[] _names;
    private readonly long[] _bytes;
    private readonly long[] _written;
    private readonly long[] _accessed;

    private FileIndex(string root, string source, DateTime builtUtc, string[] folders, int count, int[] folder, int[] nameStart,
        ushort[] nameLength, char[] names, long[] bytes, long[] written, long[] accessed)
    {
        Root = root;
        Source = source;
        BuiltUtc = builtUtc;
        _folders = folders;
        Count = count;
        _folder = folder;
        _nameStart = nameStart;
        _nameLength = nameLength;
        _names = names;
        _bytes = bytes;
        _written = written;
        _accessed = accessed;
    }

    /// <summary>The folder the map covered; the index answers for it and anything below it.</summary>
    public string Root { get; }

    /// <summary>"walk" (folder listings) or "mft" (the drive's file table).</summary>
    public string Source { get; }

    /// <summary>When the files were read.</summary>
    public DateTime BuiltUtc { get; }

    public int Count { get; }

    public int FolderCount => _folders.Length;

    /// <summary>Roughly what the index holds in memory, for the memory guard and the report.</summary>
    public long ApproximateBytes =>
        (long)_folder.Length * (4 + 4 + 2 + 8 + 8 + 8) + (long)_names.Length * 2
        + _folders.Sum(f => 24L + f.Length * 2 + 8);

    /// <summary>Whether this index answers for a folder: the folder is the index's root or inside it.</summary>
    public bool Covers(string folder) => IsUnder(Path.GetFullPath(folder).TrimEnd('\\', '/'), Root.TrimEnd('\\', '/'));

    private static bool IsUnder(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.Length > root.Length && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
           && (path[root.Length] is '\\' or '/' || root.EndsWith(':'));

    /// <summary>Every file at or below a folder, as the walk would describe it. Throws if the folder is not covered.</summary>
    public IEnumerable<FileFacts> Under(string folder, CancellationToken ct = default)
    {
        var want = Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (!IsUnder(want, Root.TrimEnd('\\', '/'))) throw new ArgumentException($"{folder} is not inside the indexed {Root}.", nameof(folder));
        var inside = new bool[_folders.Length];
        for (var i = 0; i < _folders.Length; i++) inside[i] = IsUnder(_folders[i].TrimEnd('\\', '/'), want);
        return Enumerate(inside, ct);
    }

    private IEnumerable<FileFacts> Enumerate(bool[] inside, CancellationToken ct)
    {
        for (var i = 0; i < Count; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            var f = _folder[i];
            if (!inside[f]) continue;
            yield return new FileFacts(Path.Join(_folders[f], _names.AsSpan(_nameStart[i], _nameLength[i])), _bytes[i],
                new DateTime(_written[i], DateTimeKind.Utc), new DateTime(_accessed[i], DateTimeKind.Utc));
        }
    }

    /// <summary>
    /// Collects files while a map is made. Thread safe: each listed folder hands its files over in
    /// one call. Once more than the limit arrive the collected files are let go and
    /// <see cref="Overflowed"/> is set, so a huge drive costs no memory beyond the map itself.
    /// </summary>
    public sealed class Builder(string root, string source, int maxFiles = DefaultMaxFiles)
    {
        private readonly object _gate = new();
        private readonly List<string> _folders = [];
        private int[] _folder = new int[1024];
        private int[] _nameStart = new int[1024];
        private ushort[] _nameLength = new ushort[1024];
        private long[] _bytes = new long[1024];
        private long[] _written = new long[1024];
        private long[] _accessed = new long[1024];
        private char[] _names = new char[16 * 1024];
        private int _count, _chars;
        private readonly DateTime _started = DateTime.UtcNow;

        public bool Overflowed { get; private set; }

        public int Count => _count;

        /// <summary>A folder's files: name, length, last write, last access (UTC ticks).</summary>
        public readonly record struct Entry(string Name, long Bytes, long WrittenTicks, long AccessedTicks);

        /// <summary>Adds the files found directly in one folder.</summary>
        public void AddFolder(string folderPath, IReadOnlyList<Entry> files)
        {
            if (files.Count == 0) return;
            lock (_gate)
            {
                if (Overflowed) return;
                if (_count + files.Count > maxFiles) { Overflow(); return; }
                var id = _folders.Count;
                _folders.Add(folderPath);
                foreach (var f in files) Add(id, f);
            }
        }

        /// <summary>Adds one file in a folder added with <see cref="FolderId"/>. Not thread safe; for single-threaded builders.</summary>
        internal void AddFile(int folderId, Entry f)
        {
            if (Overflowed) return;
            if (_count + 1 > maxFiles) { Overflow(); return; }
            Add(folderId, f);
        }

        /// <summary>Registers a folder and returns its number. Not thread safe; for single-threaded builders.</summary>
        internal int FolderId(string folderPath)
        {
            _folders.Add(folderPath);
            return _folders.Count - 1;
        }

        private void Overflow()
        {
            Overflowed = true;
            _folders.Clear();
            _folder = []; _nameStart = []; _nameLength = []; _bytes = []; _written = []; _accessed = []; _names = [];
            _count = 0; _chars = 0;
        }

        private void Add(int folderId, Entry f)
        {
            if (_count == _folder.Length)
            {
                var n = _count * 2;
                Array.Resize(ref _folder, n); Array.Resize(ref _nameStart, n); Array.Resize(ref _nameLength, n);
                Array.Resize(ref _bytes, n); Array.Resize(ref _written, n); Array.Resize(ref _accessed, n);
            }
            var length = Math.Min(f.Name.Length, ushort.MaxValue);
            if (_chars + length > _names.Length) Array.Resize(ref _names, Math.Max(_names.Length * 2, _chars + length));
            f.Name.AsSpan(0, length).CopyTo(_names.AsSpan(_chars));
            _folder[_count] = folderId;
            _nameStart[_count] = _chars;
            _nameLength[_count] = (ushort)length;
            _bytes[_count] = f.Bytes;
            _written[_count] = f.WrittenTicks;
            _accessed[_count] = f.AccessedTicks;
            _chars += length;
            _count++;
        }

        /// <summary>The finished index, trimmed to size; null when the limit was passed.</summary>
        public FileIndex? Build(DateTime? builtUtc = null)
        {
            lock (_gate)
            {
                if (Overflowed) return null;
                var n = _count;
                Array.Resize(ref _folder, n); Array.Resize(ref _nameStart, n); Array.Resize(ref _nameLength, n);
                Array.Resize(ref _bytes, n); Array.Resize(ref _written, n); Array.Resize(ref _accessed, n);
                Array.Resize(ref _names, _chars);
                return new FileIndex(Path.GetFullPath(root), source, builtUtc ?? _started, [.. _folders], n,
                    _folder, _nameStart, _nameLength, _names, _bytes, _written, _accessed);
            }
        }
    }
}
