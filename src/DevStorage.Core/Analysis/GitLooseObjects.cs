using System.Text.RegularExpressions;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>A git repository whose loose objects take a lot of space.</summary>
public sealed record GitLooseRepo(string Repository, long LooseBytes, int LooseCount)
{
    /// <summary>git's own command: packs loose objects together, compressed against each other. Nothing in the history is lost.</summary>
    public string Command => $"git -C \"{Repository}\" gc";
}

/// <summary>
/// Git first saves every new file version as a separate compressed "loose" object and packs them together only now
/// and then. In busy repositories (or ones where git's automatic packing never ran) loose objects reach hundreds of
/// MB; <c>git gc</c> packs them, usually into a small fraction of the space. Only file sizes are read, as git's own
/// count-objects does; how much a pack saves depends on the content, so no saving is promised.
/// </summary>
public static partial class GitLooseObjects
{
    public const long ReportFromBytes = 50L * 1024 * 1024;

    [GeneratedRegex("^[0-9a-f]{2}$")]
    private static partial Regex ObjectFolder();

    /// <summary>Repositories under a folder (each .git folder; linked worktrees share their main repository's objects).</summary>
    public static IReadOnlyList<string> Find(string root, int maxDepth = ProjectScanner.MaxDepth)
    {
        var found = new List<string>();
        Walk(root, 0);
        return found;

        void Walk(string dir, int depth)
        {
            if (depth > maxDepth) return;
            if (Directory.Exists(Path.Combine(dir, ".git", "objects"))) found.Add(dir);
            List<string> children;
            try { children = Directory.EnumerateDirectories(dir).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.') || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                try { if (new DirectoryInfo(child).LinkTarget is not null) continue; }
                catch (IOException) { continue; }
                Walk(child, depth + 1);
            }
        }
    }

    /// <summary>Repositories with at least <see cref="ReportFromBytes"/> of loose objects, largest first.</summary>
    public static IReadOnlyList<GitLooseRepo> Measure(IEnumerable<string> repositories, long fromBytes = ReportFromBytes)
    {
        var result = new List<GitLooseRepo>();
        foreach (var repo in repositories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var objects = Path.Combine(repo, ".git", "objects");
            long bytes = 0;
            var count = 0;
            try
            {
                foreach (var folder in new DirectoryInfo(objects).EnumerateDirectories())
                {
                    if (!ObjectFolder().IsMatch(folder.Name)) continue;
                    foreach (var file in folder.EnumerateFiles())
                    {
                        bytes += file.Length;
                        count++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (bytes >= fromBytes) result.Add(new GitLooseRepo(repo, bytes, count));
        }
        return result.OrderByDescending(r => r.LooseBytes).ToList();
    }
}

/// <summary>A git repository whose Git LFS store keeps a lot of large-file versions.</summary>
public sealed record GitLfsRepo(string Repository, long LfsBytes, int LfsCount)
{
    /// <summary>
    /// Git LFS's own command: removes local copies of old large-file versions that the server also has
    /// (--verify-remote checks each one first). The files of the current checkout stay.
    /// </summary>
    public string Command => $"git -C \"{Repository}\" lfs prune --verify-remote";
}

/// <summary>
/// Git LFS keeps every version of a large file it ever downloaded under .git\lfs\objects and removes old ones only
/// when someone runs git lfs prune. Only file sizes are read; nothing is run or removed here.
/// </summary>
public static class GitLfsObjects
{
    /// <summary>Repositories with at least <paramref name="fromBytes"/> in their LFS store, largest first.</summary>
    public static IReadOnlyList<GitLfsRepo> Measure(IEnumerable<string> repositories, long fromBytes = GitLooseObjects.ReportFromBytes)
    {
        var result = new List<GitLfsRepo>();
        foreach (var repo in repositories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var store = Path.Combine(repo, ".git", "lfs", "objects");
            if (!Directory.Exists(store)) continue;
            long bytes = 0;
            var count = 0;
            try
            {
                foreach (var file in new DirectoryInfo(store).EnumerateFiles("*", new EnumerationOptions
                    { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    bytes += file.Length;
                    count++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (bytes >= fromBytes) result.Add(new GitLfsRepo(repo, bytes, count));
        }
        return result.OrderByDescending(r => r.LfsBytes).ToList();
    }
}
