/// <summary>
/// What <c>sparewise --help</c> prints: every command with one line on what it does. Command names and options are
/// the same in every language, so the list is in English, like --version; AGENTS.md has the full reference.
/// </summary>
public static class CliHelp
{
    public const string Text = """
        sparewise: see what fills your drive and free space you can get back. Nothing changes without a plan you approve.

        Look (changes nothing):
          sparewise [FOLDER]               scan the known caches (and projects under FOLDER)
          status                           one summary: free space, days until full, what could be freed
          overview                         why the drive is full, in parts
          map FOLDER [--fast]              every folder by size
          find "QUERY" [FOLDER]            files by size, type, age (>1GB, type:video, old:1y)
          types | ages [FOLDER]            bytes by kind of file | by when files last changed
          growth | media | downloads | models | apps | system | limits | runtimes | ai-tools
          node-copies | py-copies | idle-projects | git-loose | project-models FOLDER
          editor-leftovers | worktrees FOLDER | docker | unused-nuget FOLDER | audit | held

        Change (asks first, or follows your policy; most changes can be put back):
          plan --free 20GB | --compress    propose; nothing changes yet
          apply PLAN-ID                    carry out a plan (set aside or Recycle Bin)
          free 20GB                        plan, apply under policy, check the result
          undo RUN-ID                      put back what a run moved or compressed
          autopilot --floor 50GB [--apply] keep a free-space floor by compressing
          actions list | plan | apply | undo | runs     startup programs, Windows junk, npm tools
          hibernate PROJECT | restore-project ARCHIVE | clear-projects FOLDER

        For AI assistants and scripts:
          mcp                              Model Context Protocol server on stdio
          --json                           machine-readable output on any command
          watch | report                   events as JSON lines | status files for many machines

          --version                        the version
        More: https://github.com/sparewise/sparewise#for-ai-assistants
        Provided as is, without warranty; keep backups. Terms: https://sparewise.app/terms/
        """;

    /// <summary>A bare word (no slash, backslash, colon or dot) that is not a folder: a mistyped command.</summary>
    public static bool LooksLikeCommand(string arg) =>
        arg.Length > 0 && arg.IndexOfAny(['\\', '/', ':', '.']) < 0;
}
