using System.Diagnostics;

namespace DevStorage.Core.Scanning;

/// <summary>
/// Whether git tracks any file inside a folder. Some projects commit their dist, build or vendor folder; a folder
/// with committed files is the project's own content, never build output, so it is not offered. Asks git itself
/// (git ls-files, which reads only git's index). Outside a repository, or when git cannot be asked, it says false and
/// the name-and-project-file rules decide as before.
/// </summary>
public static class GitTracked
{
    /// <summary>Replaceable for tests: runs git with the arguments in the folder, returning whether it printed anything.</summary>
    public static Func<string, string[], bool?> PrintsAnything { get; set; } = RunGit;

    public static bool HasTrackedFiles(string folder)
    {
        var repo = RepositoryOf(folder);
        if (repo is null) return false;
        var relative = Path.GetRelativePath(repo, folder).Replace('\\', '/');
        return PrintsAnything(repo, ["ls-files", "-z", "--", relative]) == true;
    }

    /// <summary>The nearest folder above with a .git (folder, or file for a linked worktree).</summary>
    public static string? RepositoryOf(string folder)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\', '/'));
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static bool? RunGit(string workingFolder, string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = workingFolder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) start.ArgumentList.Add(a);
            using var git = Process.Start(start);
            if (git is null) return null;
            var any = git.StandardOutput.Read() >= 0;
            if (!git.WaitForExit(15_000)) { try { git.Kill(); } catch (InvalidOperationException) { } return null; }
            if (any) return true;
            return git.ExitCode == 0 ? false : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
