using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;

namespace DevStorage.Core.Engine;

/// <summary>
/// Removals that are not a scanned location: old Windows junk files, empty folders, folders an
/// uninstalled app left behind, and the originals of a folder after a verified copy. They go
/// through the engine like everything else (re-checked, audited, verified); this is where their
/// steps are made and where the rule for each is checked again at the moment it runs.
/// </summary>
public static class Removals
{
    public const string Junk = "rule:junk";
    public const string EmptyFolder = "rule:empty-folder";
    public const string AppLeftover = "rule:app-leftover";
    public const string MovedOriginal = "rule:moved-original";
    public const string Model = "rule:model";
    public const string UnusedPart = "rule:unused-part";
    public const string ExtensionLeftover = "rule:extension-leftover";
    public const string HibernatedOriginal = "rule:hibernated-original";
    public const string ProjectBuild = "rule:project-build";
    public const string EditorBackup = "rule:editor-backup";
    public const string VisualStudioCache = "rule:vs-component-cache";
    public const string WorkspaceLeftover = "rule:workspace-leftover";

    /// <summary>An editor workspace folder whose project folder is gone, with no AI chats in it.</summary>
    public static PlanStep WorkspaceLeftoverAt(string path, long bytes, string name) =>
        Step(WorkspaceLeftover, path, bytes, name, "An editor's folder for a project that no longer exists");

    /// <summary>One Visual Studio version's component cache; Visual Studio makes it again at its next start.</summary>
    public static PlanStep VisualStudioCacheAt(string path, long bytes, string name) =>
        Step(VisualStudioCache, path, bytes, name, "Visual Studio's component cache; it is made again when Visual Studio starts");

    /// <summary>An editor's backup copy of its state database; the live database stays.</summary>
    public static PlanStep EditorBackupAt(string path, long bytes, string name) =>
        Step(EditorBackup, path, bytes, name, "A backup copy of an editor's state database; the live database stays");

    /// <summary>A project's build or dependency folder (node_modules, venv, target, bin/obj...): rebuilt from the project.</summary>
    public static PlanStep ProjectBuildAt(string folder, long bytes, string name) =>
        Step(ProjectBuild, folder, bytes, name, "A project's build or dependency folder; the project rebuilds it");

    /// <summary>A project packed into a verified archive; the archive is checked again before the project goes to the Recycle Bin.</summary>
    public static PlanStep HibernatedOriginalAt(string project, string archive, long bytes) =>
        Step(HibernatedOriginal, project, bytes, Path.GetFileName(project), "A project packed into an archive that was checked file by file") with { VerifiedCopy = archive };

    /// <summary>An editor extension folder no profile uses any more (an older version or an unfinished install).</summary>
    public static PlanStep ExtensionLeftoverAt(string path, long bytes, string name) =>
        Step(ExtensionLeftover, path, bytes, name, "An editor extension folder no profile uses any more");

    /// <summary>The files of one package cache nothing has read for 90 days; the rest of the cache stays.</summary>
    public static PlanStep UnusedPartOf(DevStorage.Core.Analysis.CacheAge age) =>
        Step(UnusedPart, age.Path, age.StaleBytes, age.Name + " (unused part)", $"Files nothing has read for {age.Days} days; what was used recently stays");

    public static PlanStep ModelFolderAt(string path, long bytes, string name) =>
        Step(Model, path, bytes, name, "A downloaded AI model the person chose to remove; it can be downloaded again");

    public static PlanStep JunkFile(JunkFile f) => Step(Junk, f.Path, f.Bytes, Path.GetFileName(f.Path), "Old Windows junk file");
    public static PlanStep EmptyFolderAt(string path) => Step(EmptyFolder, path, 0, Path.GetFileName(path), "Folder with no files in it");
    public static PlanStep AppLeftoverAt(string path, long bytes, string app) => Step(AppLeftover, path, bytes, app, "Left behind by an uninstalled app");
    public static PlanStep MovedOriginalAt(string source, string verifiedCopy, long bytes) =>
        Step(MovedOriginal, source, bytes, Path.GetFileName(source), "Original of a folder copied and verified elsewhere") with { VerifiedCopy = verifiedCopy };

    /// <summary>A plan the person has just confirmed in the window; it expires quickly.</summary>
    public static Plan Plan(IEnumerable<PlanStep> steps, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        return new Plan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedUtc = now,
            ExpiresUtc = now + Planner.PlanLifetime,
            TargetBytes = 0,
            Steps = steps.ToList()
        };
    }

    private static PlanStep Step(string kind, string path, long bytes, string name, string reason) => new()
    {
        ItemId = kind, Name = name, Path = path, Bytes = bytes, Action = ActionKind.Recycle, Reason = reason
    };

    public static bool IsRemovalKind(string itemId) => itemId.StartsWith("rule:", StringComparison.Ordinal);
}

/// <summary>
/// The rules for <see cref="Removals"/>, held here with the real folders they apply to, so a plan
/// can never widen them: a step called "junk" for a file in Documents is refused.
/// </summary>
public sealed class RemovalRules
{
    /// <summary>Where junk may be: the temp, error-report and crash-dump folders.</summary>
    public WindowsJunk.Roots JunkRoots { get; init; } = WindowsJunk.DefaultRoots();

    /// <summary>Where uninstalled apps leave folders: AppData (roaming and local) and ProgramData.</summary>
    public IReadOnlyList<string> LeftoverRoots { get; init; } =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
    ];

    /// <summary>Folders the empty-folder tidy never touches; null means the real Windows places of every account.</summary>
    public IReadOnlyList<string>? TidyProtectedRoots { get; init; }

    public static RemovalRules Default { get; } = new();

    /// <summary>The verdict for a removal step, or null when the step is not a removal kind (a scanned location).</summary>
    public CleanupVerdict? Check(PlanStep step, DateTime nowUtc)
    {
        if (!Removals.IsRemovalKind(step.ItemId)) return null;
        try
        {
            // Keys, certificates and credential files are never removed, whatever the rule says.
            if (SecretFiles.IsSecretPath(step.Path)) return No("A key, certificate or credential file is never removed.");
            // Build output and downloaded models are made again from elsewhere (packages ship test certificates),
            // so only the folders a person's own files could be in are looked inside.
            if (step.ItemId is not (Removals.ProjectBuild or Removals.Model or Removals.UnusedPart) &&
                SecretFiles.FindInFolder(step.Path) is { } secret)
                return No($"It holds {Path.GetFileName(secret)}, a key or credential file, so it stays.");
            return step.ItemId switch
            {
                Removals.Junk => CheckJunk(step.Path, nowUtc),
                Removals.EmptyFolder => CheckEmptyFolder(step.Path),
                Removals.AppLeftover => CheckLeftover(step.Path),
                Removals.MovedOriginal => CheckMovedOriginal(step.Path, step.VerifiedCopy),
                Removals.Model => CheckModel(step.Path),
                Removals.UnusedPart => CheckUnusedPart(step.Path),
                Removals.HibernatedOriginal => CheckHibernated(step.Path, step.VerifiedCopy),
                Removals.ProjectBuild => CheckProjectBuild(step.Path),
                Removals.WorkspaceLeftover => DevStorage.Core.Analysis.EditorWorkspaceLeftovers.IsRemovable(step.Path)
                    ? Yes("The project this editor folder was for no longer exists, and it holds no chats.")
                    : No("The project is there again, it holds chats, or it changed recently; it stays."),
                Removals.VisualStudioCache => DevStorage.Core.Analysis.VisualStudioCaches.IsCache(step.Path)
                    ? Yes("Visual Studio's component cache, which Visual Studio makes again when it starts.")
                    : No("Not a Visual Studio component cache; it stays."),
                Removals.EditorBackup => DevStorage.Core.Analysis.EditorStateBackups.IsBackup(step.Path)
                    ? Yes("A backup copy of the editor's state database, with the live database beside it.")
                    : No("Not an editor's state backup, or the live database is missing; it stays."),
                Removals.ExtensionLeftover => DevStorage.Core.Analysis.EditorExtensionLeftovers.IsLeftover(step.Path)
                    ? Yes("No profile of the editor lists this extension folder, and it has not changed for two days.")
                    : No("The editor lists this extension folder, or it changed recently; it stays."),
                _ => No("Unknown kind of removal.")
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return No("It could not be checked: " + ex.Message);
        }
    }

    private CleanupVerdict CheckJunk(string path, DateTime nowUtc)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return No("The file is gone.");
        if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) return No("A link or system file is never removed.");
        var age = nowUtc - WindowsJunk.Touched(info);
        if (Under(path, JunkRoots.Temp)) return age >= WindowsJunk.TempAge ? Yes("A temporary file untouched for a week.") : No("Changed in the last week.");
        if (Under(path, JunkRoots.ErrorReports) || Under(path, JunkRoots.CrashDumps))
            return age >= WindowsJunk.ReportAge ? Yes("An old error report or crash dump.") : No("Written in the last day.");
        return No("Not in a temporary, error-report or crash-dump folder.");
    }

    private CleanupVerdict CheckEmptyFolder(string path)
    {
        // The engine is the last check whoever asks, so the finder's protected places (Windows, program
        // folders, app data) are checked here too, not only Windows places and profile folders.
        if (TidyProtectedRoots is null && (Leftovers.IsWindowsPlace(path) || Leftovers.IsProfileFolder(path) ||
                                           Leftovers.IsProtected(path, Leftovers.DefaultProtectedRoots())))
            return No("A Windows place, a program or app-data folder, or a profile's own folder is never removed.");
        if (TidyProtectedRoots is { } roots && Leftovers.IsProtected(path, roots)) return No("A protected folder.");
        return Leftovers.IsStillEmpty(path) ? Yes("The folder holds no file.") : No("The folder is no longer empty.");
    }

    private CleanupVerdict CheckLeftover(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists) return No("The folder is gone.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return No("A link is never followed or removed.");
        // Only a folder one or two levels inside AppData or ProgramData, named specifically enough.
        var root = LeftoverRoots.FirstOrDefault(r => r.Length > 0 && Under(path, r));
        if (root is null) return No("Not inside AppData or ProgramData.");
        var depth = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Length;
        if (depth is < 1 or > 2) return No("Not an app's own folder.");
        if (!AppLeftovers.IsSafeName(info.Name)) return No("A name many apps share.");
        return AppLeftovers.RecentlyWritten(path, DateTime.UtcNow)
            ? No("Something wrote to it in the last month, so a program still uses it.")
            : Yes("Left behind by an uninstalled app.");
    }

    /// <summary>Where downloaded models live: Hugging Face repo folders, and LM Studio publisher/model folders.</summary>
    public string HuggingFaceHub { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "huggingface", "hub");

    public IReadOnlyList<string> LmStudioRoots { get; init; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lmstudio", "models"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "lm-studio", "models")
    ];

    /// <summary>Only one model's own folder, exactly where its tool keeps it: never the hub, a publisher folder or anything else.</summary>
    /// <summary>Only the exact folder of a cache whose files stand alone (npm, pip, NuGet, Yarn) qualifies.</summary>
    /// <summary>Still that tool's output beside its project file, not committed to git, and not in a protected place.</summary>
    private static CleanupVerdict CheckProjectBuild(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (!info.Exists) return No("The folder is gone.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return No("A link is never followed or removed.");
        var project = info.Parent?.FullName;
        if (project is null || !DevStorage.Core.Scanning.ProjectScanner.IsArtifact(info.FullName, project))
            return No("Not a build or dependency folder of the project it is in (or it holds files committed to git).");
        var verdict = CleanupSafety.Evaluate(new DevStorage.Core.Models.ProjectArtifact { ProjectPath = project, ArtifactPath = info.FullName, ArtifactKind = info.Name });
        return verdict.CanDelete ? Yes(verdict.Reason) : No(verdict.Reason);
    }

    private static CleanupVerdict CheckHibernated(string project, string? archive)
    {
        if (archive is null) return No("There is no archive to check.");
        return DevStorage.Core.Analysis.ProjectHibernation.Verify(archive, project) is { } problem
            ? No(problem)
            : Yes("Every file of the project, apart from what rebuilds by itself, is in the archive unchanged.");
    }

    private static CleanupVerdict CheckUnusedPart(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists) return No("The cache is gone.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return No("A link is never followed or removed.");
        var known = Locations.KnownLocations.All.Any(l => DevStorage.Core.Analysis.CacheStaleness.PartlyClearable.Contains(l.Id) &&
            SamePath(Environment.ExpandEnvironmentVariables(l.PathTemplate), info.FullName));
        return known ? Yes("A package cache whose unused files are fetched again only if a project ever asks for them.")
                     : No("Only the unused part of a known package cache is cleared this way.");
    }

    private CleanupVerdict CheckModel(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists) return No("The model is gone.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return No("A link is never followed or removed.");
        if (SamePath(info.Parent?.FullName, HuggingFaceHub) && info.Name.StartsWith("models--", StringComparison.Ordinal))
            return Yes("One Hugging Face model; it can be downloaded again.");
        if (LmStudioRoots.Any(r => SamePath(info.Parent?.Parent?.FullName, r)) && info.EnumerateFiles("*.gguf").Any())
            return Yes("One LM Studio model; it can be downloaded again.");
        return No("Not one model's own folder in Hugging Face or LM Studio.");
    }

    private static bool SamePath(string? a, string b) =>
        !string.IsNullOrEmpty(a) && b.Length > 0 &&
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static CleanupVerdict CheckMovedOriginal(string source, string? copy)
    {
        if (copy is null || !Directory.Exists(copy)) return No("The verified copy is missing.");
        if (!Directory.Exists(source)) return No("The original is gone.");
        // File by file: every file of the original must be in the copy at the same place and size. A file
        // that cannot be read is not skipped; it keeps the original where it is.
        try
        {
            foreach (var file in new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions
                         { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var copied = new FileInfo(Path.Combine(copy, Path.GetRelativePath(source, file.FullName)));
                if (!copied.Exists || copied.Length != file.Length)
                    return No($"The copy is not complete ({Path.GetRelativePath(source, file.FullName)}); the original stays.");
                // The copy carries the original's modified time; a later one means the file was edited after copying.
                if (file.LastWriteTimeUtc > copied.LastWriteTimeUtc.AddSeconds(2))
                    return No($"{Path.GetRelativePath(source, file.FullName)} changed after it was copied; the original stays.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return No("Part of the original could not be read, so it cannot be checked; the original stays.");
        }
        return Yes("A full copy is in the new place, file by file.");
    }

    private static bool Under(string path, string root)
    {
        if (string.IsNullOrEmpty(root)) return false;
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var r = Path.GetFullPath(root).TrimEnd('\\', '/');
        return full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static CleanupVerdict Yes(string reason) => new() { Eligibility = CleanupEligibility.Eligible, Reason = reason };
    private static CleanupVerdict No(string reason) => new() { Eligibility = CleanupEligibility.Refused, Reason = reason };
}
