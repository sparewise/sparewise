using System.Diagnostics;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public enum WorktreeState
{
    /// <summary>Its branch is merged into the main branch and it has no uncommitted changes.</summary>
    MergedAndClean,

    /// <summary>Git already considers it prunable (its folder is gone).</summary>
    Prunable,

    /// <summary>Has uncommitted changes, or its branch is not merged. Never suggested.</summary>
    InUse
}

public sealed record Worktree(
    string RepositoryPath, string Path, string? Branch, WorktreeState State, long Bytes, string Reason)
{
    /// <summary>Git's own command to remove it; this tool never removes a worktree itself.</summary>
    public string RemoveCommand => State == WorktreeState.Prunable
        ? $"git -C \"{RepositoryPath}\" worktree prune"
        : $"git -C \"{RepositoryPath}\" worktree remove \"{Path}\"";
}

/// <summary>
/// Extra git worktrees left behind, typically by AI coding agents that create
/// one per task. A worktree is suggested only if its branch is merged into the
/// main branch and it has no uncommitted changes, or git already marks it
/// prunable. Anything else may hold unsaved work and is reported as in use.
///
/// Uses git itself for every judgement; if git is not installed, nothing is
/// reported rather than guessed.
/// </summary>
public static class GitWorktrees
{
    public static async Task<IReadOnlyList<Worktree>> AnalyseAsync(string projectsRoot, CancellationToken ct = default)
    {
        var results = new List<Worktree>();

        foreach (var repo in FindRepositories(projectsRoot))
        {
            ct.ThrowIfCancellationRequested();

            var list = Git(repo, "worktree", "list", "--porcelain");
            if (list is null) continue;

            var main = DefaultBranch(repo);
            var merged = main is null
                ? new HashSet<string>()
                : (Git(repo, "branch", "--merged", main, "--format=%(refname:short)") ?? "")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.Ordinal);

            var entries = ParsePorcelain(list);

            // The first entry is the main working tree; only the extra ones are candidates.
            foreach (var entry in entries.Skip(1))
            {
                if (entry.Prunable)
                {
                    results.Add(new Worktree(repo, entry.Path, entry.Branch, WorktreeState.Prunable, 0,
                        "Its folder is gone; git keeps a stale record."));
                    continue;
                }

                if (!Directory.Exists(entry.Path)) continue;

                var status = Git(entry.Path, "status", "--porcelain");
                var clean = status is not null && status.Trim().Length == 0;
                var isMerged = entry.Branch is not null && merged.Contains(entry.Branch) && entry.Branch != main;

                // git worktree remove refuses untracked and changed files but deletes ignored ones
                // without asking, and those are often what exists only here: .env, a local database.
                var keptOnlyHere = clean && isMerged
                    ? KeptOnlyHere(Git(entry.Path, "status", "--porcelain", "--ignored"))
                    : [];

                var (state, reason) = (clean, isMerged) switch
                {
                    (true, true) when keptOnlyHere.Count > 0 => (WorktreeState.InUse,
                        $"Holds files git ignores, which removing it would delete: {string.Join(", ", keptOnlyHere.Take(3))}" +
                        (keptOnlyHere.Count > 3 ? $" and {keptOnlyHere.Count - 3} more." : ".")),
                    (true, true) => (WorktreeState.MergedAndClean, $"Branch {entry.Branch} is merged into {main}, and nothing is uncommitted."),
                    (false, _) => (WorktreeState.InUse, "Has uncommitted changes."),
                    _ => (WorktreeState.InUse, entry.Branch is null ? "Detached, not on a branch." : $"Branch {entry.Branch} is not merged into {main}.")
                };

                var size = await new DirectorySizer().MeasureAsync(entry.Path, ct).ConfigureAwait(false);
                results.Add(new Worktree(repo, entry.Path, entry.Branch, state, size.SizeBytes, reason));
            }
        }

        return results.OrderBy(w => w.State).ThenByDescending(w => w.Bytes).ToList();
    }

    /// <summary>Ignored folders that a build or install makes again. Anything else ignored may exist only here.</summary>
    private static readonly HashSet<string> RebuiltByTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "dist", "build", "out", "target", ".venv", "venv", "__pycache__",
        ".pytest_cache", ".mypy_cache", ".ruff_cache", ".next", ".nuxt", ".turbo", ".gradle", ".vs", "coverage"
    };

    /// <summary>
    /// Ignored entries from <c>git status --porcelain --ignored</c> other than build output.
    /// Null output (git failed) counts as unknown, so the worktree is not suggested.
    /// </summary>
    internal static IReadOnlyList<string> KeptOnlyHere(string? porcelainIgnored)
    {
        if (porcelainIgnored is null) return ["(git could not list ignored files)"];

        var kept = new List<string>();
        foreach (var raw in porcelainIgnored.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("!! ", StringComparison.Ordinal)) continue;

            var path = line[3..].Trim('"');
            var first = path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? path;
            var last = path.TrimEnd('/').Split('/').Last();
            if (RebuiltByTools.Contains(first) || RebuiltByTools.Contains(last)) continue;

            kept.Add(path);
        }
        return kept;
    }

    internal sealed record Entry(string Path, string? Branch, bool Prunable);

    internal static List<Entry> ParsePorcelain(string porcelain)
    {
        var entries = new List<Entry>();
        string? path = null, branch = null;
        var prunable = false;

        foreach (var raw in porcelain.Split('\n').Append(""))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                if (path is not null) entries.Add(new Entry(System.IO.Path.GetFullPath(path), branch, prunable));
                path = null; branch = null; prunable = false;
                continue;
            }

            if (line.StartsWith("worktree ", StringComparison.Ordinal)) path = line["worktree ".Length..];
            else if (line.StartsWith("branch refs/heads/", StringComparison.Ordinal)) branch = line["branch refs/heads/".Length..];
            else if (line.StartsWith("prunable", StringComparison.Ordinal)) prunable = true;
        }

        return entries;
    }

    private static string? DefaultBranch(string repo)
    {
        // The remote's default if known, else main or master if present.
        var remoteHead = Git(repo, "symbolic-ref", "--short", "refs/remotes/origin/HEAD")?.Trim();
        if (!string.IsNullOrEmpty(remoteHead)) return remoteHead.StartsWith("origin/") ? remoteHead["origin/".Length..] : remoteHead;

        foreach (var candidate in new[] { "main", "master" })
            if (Git(repo, "rev-parse", "--verify", "--quiet", "refs/heads/" + candidate) is not null) return candidate;

        return null;
    }

    /// <summary>Repositories under the root: folders containing a .git directory. Not inside node_modules etc.</summary>
    internal static IEnumerable<string> FindRepositories(string root)
    {
        if (!Directory.Exists(root)) yield break;

        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));

        while (pending.Count > 0)
        {
            var (dir, depth) = pending.Pop();

            // A .git folder (not a file: worktrees have a .git file pointing home).
            if (Directory.Exists(System.IO.Path.Combine(dir, ".git")))
            {
                yield return dir;
                continue;   // nested repositories are unusual; not searched
            }

            if (depth >= 4) continue;

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden
                }).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = System.IO.Path.GetFileName(child);
                if (name is "node_modules" or "bin" or "obj" or "target" or "dist" or "build" or ".venv" or "venv") continue;
                pending.Push((child, depth + 1));
            }
        }
    }

    /// <summary>Runs git; null if git is missing or the command fails.</summary>
    private static string? Git(string workingDirectory, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in args) start.ArgumentList.Add(a);

            using var process = Process.Start(start);
            if (process is null) return null;

            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(30_000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            _ = errors.Wait(5_000);
            return process.HasExited && process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
