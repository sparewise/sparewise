using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>Whether something on the drive could come back if it were gone.</summary>
public enum Comeback
{
    /// <summary>Rebuilds itself when needed: caches, temp files, project build output.</summary>
    Rebuilds,
    /// <summary>Can be downloaded or installed again: programs, games, AI models, installers with a recorded source.</summary>
    Downloadable,
    /// <summary>Windows itself and system files: not the person's to remove, not theirs to lose.</summary>
    Windows,
    /// <summary>Not known to exist anywhere else: the person's files, and app data the app cannot place.</summary>
    OnlyHere
}

/// <summary>What one rule says about a folder: this path and everything under it, unless a deeper rule says otherwise.</summary>
public sealed record ComebackRule(string Path, Comeback Kind);

/// <summary>A drive in four parts, with the biggest folders of each part to start from.</summary>
public sealed record ReplaceabilityResult(
    IReadOnlyDictionary<Comeback, long> Bytes,
    IReadOnlyDictionary<Comeback, IReadOnlyList<(string Path, long Bytes)>> Biggest)
{
    public long Total => Bytes.Values.Sum();
    public long Of(Comeback kind) => Bytes.TryGetValue(kind, out var b) ? b : 0;
}

/// <summary>
/// "Can it come back?" for every byte on a drive, from the drive map's folder
/// tree. Each folder takes the most specific rule that covers it: its own exact
/// path (a known cache, an installed program's folder, Program Files), then its
/// name (node_modules, Temp, steamapps), then whatever its parent was. Anything
/// no rule places is "only here": the safe direction, because a game's saves or
/// a mail store look like any other app data. Files sitting directly at the top
/// of a drive (page file, hibernation file) and folders that could not be read
/// count as Windows.
///
/// Reads nothing beyond the tree it is given, except the recorded download
/// source of installers in Downloads, through <see cref="DownloadsProvenance"/>.
/// </summary>
public static class Replaceability
{
    /// <summary>Folder names that rebuild themselves wherever they are.</summary>
    private static readonly HashSet<string> RebuildNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "__pycache__", ".pytest_cache", ".gradle", ".next", ".nuxt", ".turbo", ".parcel-cache",
        "INetCache", "Code Cache", "GPUCache", "ShaderCache", "DXCache", "D3DSCache"
    };

    /// <summary>Folder names whose contents can be downloaded again (game libraries).</summary>
    private static readonly HashSet<string> DownloadableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steamapps", "SteamLibrary", "Epic Games", "XboxGames"
    };

    private const int BiggestPerKind = 5;

    /// <summary>Conversation histories with AI tools: listed under AI, but nobody can download them again.</summary>
    private static readonly HashSet<string> Conversations = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude-code-history", "codex-sessions", "antigravity-conversations", "cursor-chat-state", "copilot-chat-storage", "windows-recall", "antigravity-backup", "outlook-mail"
    };

    /// <summary>
    /// What a known location is: rebuilds if its tool rebuilds it; downloadable if it
    /// comes from a public registry or model hub (package caches, AI models); otherwise
    /// only here, because conversation history, container disks and editor data cannot
    /// be fetched again.
    /// </summary>
    public static Comeback KindOf(DevStorage.Core.Models.ArtifactLocation location) =>
        location.RegeneratesAutomatically ? Comeback.Rebuilds
        : Conversations.Contains(location.Id) ? Comeback.OnlyHere
        : location.Id.StartsWith(DevStorage.Core.Locations.ChromiumAppCacheProvider.SiteDataPrefix, StringComparison.Ordinal) ? Comeback.OnlyHere
        : location.Category is DevStorage.Core.Models.ArtifactCategory.PackageCache or DevStorage.Core.Models.ArtifactCategory.AiModels ? Comeback.Downloadable
        : Comeback.OnlyHere;

    /// <summary>
    /// The usual rules for a Windows drive: its Windows and Program Files folders, temp
    /// folders, plus the given known locations and installed programs' folders.
    /// </summary>
    public static IReadOnlyList<ComebackRule> RulesFor(string driveRoot,
        IEnumerable<(string Path, Comeback Kind)> knownLocations, IEnumerable<string> installFolders)
    {
        var rules = new List<ComebackRule>
        {
            new(Path.Combine(driveRoot, "Windows"), Comeback.Windows),
            new(Path.Combine(driveRoot, "Windows", "Temp"), Comeback.Rebuilds),
            new(Path.Combine(driveRoot, "System Volume Information"), Comeback.Windows),
            new(Path.Combine(driveRoot, "$Recycle.Bin"), Comeback.Windows),
            new(Path.Combine(driveRoot, "Recovery"), Comeback.Windows),
            new(Path.Combine(driveRoot, "Program Files"), Comeback.Downloadable),
            new(Path.Combine(driveRoot, "Program Files (x86)"), Comeback.Downloadable)
        };
        rules.AddRange(knownLocations.Select(l => new ComebackRule(l.Path, l.Kind)));
        rules.AddRange(installFolders.Select(f => new ComebackRule(f, Comeback.Downloadable)));
        return rules;
    }

    public static ReplaceabilityResult Measure(FolderNode root, IReadOnlyList<ComebackRule> rules,
        IEnumerable<(string Path, long Bytes)>? downloadableFiles = null)
    {
        var byPath = Index(rules);

        var bytes = Enum.GetValues<Comeback>().ToDictionary(k => k, _ => 0L);
        var biggest = Enum.GetValues<Comeback>().ToDictionary(k => k, _ => new List<(string, long)>());

        // The top of the drive: loose files there are Windows' own (page file, hibernation file).
        bytes[Comeback.Windows] += root.OwnFilesBytes;
        foreach (var child in root.Children) Walk(child, Comeback.OnlyHere, true);

        void Walk(FolderNode node, Comeback inherited, bool topLevel)
        {
            var kind = KindAt(node, inherited, byPath);

            // A folder whose whole size has one answer is listed as one of the biggest of that kind.
            var newKind = topLevel || kind != inherited;
            if (newKind && node.Bytes > 0) biggest[kind].Add((node.FullPath, node.Bytes));

            bytes[kind] += node.OwnFilesBytes;
            foreach (var child in node.Children) Walk(child, kind, false);
        }

        // Installers in Downloads with a recorded source: move them from "only here".
        foreach (var (_, b) in downloadableFiles ?? [])
        {
            var moved = Math.Min(b, bytes[Comeback.OnlyHere]);
            bytes[Comeback.OnlyHere] -= moved;
            bytes[Comeback.Downloadable] += moved;
        }

        return new ReplaceabilityResult(bytes,
            biggest.ToDictionary(p => p.Key,
                p => (IReadOnlyList<(string, long)>)p.Value.OrderByDescending(x => x.Item2).Take(BiggestPerKind).ToList()));
    }

    /// <summary>The rules by folder; for two rules on one folder the safer reading wins (only here, then Windows, then downloadable).</summary>
    public static Dictionary<string, Comeback> Index(IReadOnlyList<ComebackRule> rules)
    {
        var byPath = new Dictionary<string, Comeback>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rules)
        {
            var key = Normal(r.Path);
            if (!byPath.TryGetValue(key, out var existing) || Rank(r.Kind) > Rank(existing)) byPath[key] = r.Kind;
        }
        return byPath;
    }

    private static Comeback KindAt(FolderNode node, Comeback inherited, Dictionary<string, Comeback> byPath) =>
        byPath.TryGetValue(Normal(node.FullPath), out var exact) ? exact
        : RebuildNames.Contains(node.Name) ? Comeback.Rebuilds
        : node.Name.Equals("Temp", StringComparison.OrdinalIgnoreCase) && node.Parent?.Name.Equals("Local", StringComparison.OrdinalIgnoreCase) == true ? Comeback.Rebuilds
        : DownloadableNames.Contains(node.Name) ? Comeback.Downloadable
        : node.Denied ? Comeback.Windows
        : inherited;

    /// <summary>
    /// What one folder mostly is, by bytes, with the same rules as <see cref="Measure"/>: its ancestors decide what
    /// it inherits, then every folder under it is counted. Used to colour the drive map by meaning.
    /// </summary>
    public static Comeback MostlyOf(FolderNode node, Dictionary<string, Comeback> byPath)
    {
        var chain = new Stack<FolderNode>();
        for (var n = node.Parent; n?.Parent is not null; n = n.Parent) chain.Push(n);   // ancestors below the drive root
        var inherited = Comeback.OnlyHere;
        foreach (var a in chain) inherited = KindAt(a, inherited, byPath);
        if (node.Parent is null) return Comeback.Windows;   // the drive root's own loose files

        var bytes = new long[4];
        var stack = new Stack<(FolderNode, Comeback)>([(node, inherited)]);
        while (stack.Count > 0)
        {
            var (n, inh) = stack.Pop();
            var kind = KindAt(n, inh, byPath);
            bytes[(int)kind] += n.OwnFilesBytes;
            foreach (var c in n.Children) stack.Push((c, kind));
        }
        var best = 0;
        for (var k = 1; k < 4; k++) if (bytes[k] > bytes[best]) best = k;
        return (Comeback)best;
    }

    private static int Rank(Comeback kind) => kind switch
    {
        Comeback.OnlyHere => 3,
        Comeback.Windows => 2,
        Comeback.Downloadable => 1,
        _ => 0
    };

    private static string Normal(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
