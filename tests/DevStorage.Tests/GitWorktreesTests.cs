using System.Diagnostics;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Real git, on repositories created in a sandbox.</summary>
public sealed class GitWorktreesTests
{
    private static bool Git(string dir, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var p = Process.Start(start)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static string? Repo(SandboxDirectory s)
    {
        var repo = s.CreateDirectory(Path.Combine("code", "app"));
        if (!Git(repo, "init", "-q", "-b", "main")) return null;   // git not installed
        Git(repo, "config", "user.email", "t@example.com");
        Git(repo, "config", "user.name", "Test");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "first");
        return repo;
    }

    [Fact]
    public async Task A_merged_clean_worktree_is_suggested_and_a_dirty_one_is_not()
    {
        using var s = new SandboxDirectory();
        var repo = Repo(s);
        if (repo is null) return;

        var done = Path.Combine(s.Root, "wt-done");
        var dirty = Path.Combine(s.Root, "wt-dirty");
        Assert.True(Git(repo, "worktree", "add", "-q", "-b", "task-done", done));
        Assert.True(Git(repo, "worktree", "add", "-q", "-b", "task-dirty", dirty));
        File.WriteAllText(Path.Combine(dirty, "unsaved.txt"), "work in progress");

        var found = await GitWorktrees.AnalyseAsync(Path.Combine(s.Root, "code"));

        var d = found.Single(w => w.Branch == "task-done");
        var u = found.Single(w => w.Branch == "task-dirty");
        Assert.Equal(WorktreeState.MergedAndClean, d.State);    // same commit as main: merged
        Assert.Equal(WorktreeState.InUse, u.State);
        Assert.Contains("uncommitted", u.Reason);
        Assert.Contains("worktree remove", d.RemoveCommand);
        Assert.True(Directory.Exists(done));                    // nothing is removed by the analysis
    }

    [Fact]
    public async Task An_unmerged_branch_is_in_use()
    {
        using var s = new SandboxDirectory();
        var repo = Repo(s);
        if (repo is null) return;

        var wt = Path.Combine(s.Root, "wt-feature");
        Assert.True(Git(repo, "worktree", "add", "-q", "-b", "feature", wt));
        File.WriteAllText(Path.Combine(wt, "b.txt"), "b");
        Git(wt, "add", ".");
        Git(wt, "commit", "-q", "-m", "feature work");

        var found = await GitWorktrees.AnalyseAsync(Path.Combine(s.Root, "code"));

        var f = found.Single(w => w.Branch == "feature");
        Assert.Equal(WorktreeState.InUse, f.State);
        Assert.Contains("not merged", f.Reason);
    }

    [Fact]
    public async Task A_merged_worktree_holding_an_ignored_env_file_is_not_suggested_but_build_output_is_fine()
    {
        using var s = new SandboxDirectory();
        var repo = Repo(s);
        if (repo is null) return;
        File.WriteAllText(Path.Combine(repo, ".gitignore"), ".env\nnode_modules/\n");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "ignore");

        var withEnv = Path.Combine(s.Root, "wt-env");
        var withBuild = Path.Combine(s.Root, "wt-build");
        Assert.True(Git(repo, "worktree", "add", "-q", "-b", "task-env", withEnv));
        Assert.True(Git(repo, "worktree", "add", "-q", "-b", "task-build", withBuild));
        File.WriteAllText(Path.Combine(withEnv, ".env"), "API_KEY=only-here");
        Directory.CreateDirectory(Path.Combine(withBuild, "node_modules", "x"));
        File.WriteAllText(Path.Combine(withBuild, "node_modules", "x", "i.js"), "1");

        var found = await GitWorktrees.AnalyseAsync(Path.Combine(s.Root, "code"));

        var e = found.Single(w => w.Branch == "task-env");
        Assert.Equal(WorktreeState.InUse, e.State);
        Assert.Contains(".env", e.Reason);
        Assert.Equal(WorktreeState.MergedAndClean, found.Single(w => w.Branch == "task-build").State);
    }

    [Fact]
    public void Ignored_build_output_is_not_kept_only_here_but_other_ignored_files_are()
    {
        Assert.Empty(GitWorktrees.KeptOnlyHere("!! node_modules/\n!! src/bin/\n!! web/.next/\n"));
        Assert.Equal(["data/local.db", ".env"], GitWorktrees.KeptOnlyHere("!! node_modules/\n!! data/local.db\n!! .env\n"));
        Assert.NotEmpty(GitWorktrees.KeptOnlyHere(null));   // git failed: unknown, so not suggested
    }

    [Fact]
    public void Porcelain_output_is_parsed_including_prunable_entries()
    {
        var entries = GitWorktrees.ParsePorcelain(
            "worktree /r\nHEAD abc\nbranch refs/heads/main\n\nworktree /r/wt\nHEAD def\nbranch refs/heads/x\nprunable gitdir file points to non-existent location\n\n");

        Assert.Equal(2, entries.Count);
        Assert.Equal("x", entries[1].Branch);
        Assert.True(entries[1].Prunable);
    }
}
