using DevStorage.Core.Models;

namespace DevStorage.Core.Cleanup;

public enum CleanupEligibility
{
    /// <summary>Rebuilds by itself. The worst case is a slower next build.</summary>
    Eligible,

    /// <summary>Real work, expensive or impossible to replace. Never offered.</summary>
    NotOffered,

    /// <summary>Failed a safety rule outright.</summary>
    Refused
}

public sealed record CleanupVerdict
{
    public required CleanupEligibility Eligibility { get; init; }
    public required string Reason { get; init; }

    public bool CanDelete => Eligibility == CleanupEligibility.Eligible;
}

/// <summary>
/// Decides what may be offered for deletion, and refuses everything else.
///
/// The rule is not "is this safe to delete" but "does this rebuild by itself".
/// A wrongly deleted package cache costs a download. A wrongly deleted model
/// costs thirty gigabytes and an afternoon. A wrongly deleted repository costs
/// someone's work. Only the first is ever offered.
///
/// Every check here is a refusal. Nothing reaches the delete path without
/// passing all of them, and the default for anything unrecognised is no.
/// </summary>
public static class CleanupSafety
{
    /// <summary>
    /// Directory names that are project artifacts and rebuild from a manifest
    /// or a build step. Anything not on this list is not a project artifact as
    /// far as deletion is concerned, whatever the scanner called it.
    /// </summary>
    private static readonly HashSet<string> RebuildableArtifacts =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", "venv", ".venv", "target", "build", "dist",
            "bin", "obj", ".next", ".nuxt", "__pycache__",
            "Library", "Intermediate", "DerivedDataCache"
        };

    /// <summary>
    /// Game-engine folders whose names people also use for their own folders: offered only when the engine's
    /// project file is beside them again at this moment, whatever the scanner or an agent's plan said.
    /// </summary>
    private static readonly HashSet<string> EngineArtifacts = new(StringComparer.OrdinalIgnoreCase) { "Library", "Intermediate", "DerivedDataCache" };

    /// <summary>
    /// Never removed regardless of anything else. A repository is not a cache,
    /// and the rest are the user's own work or the operating system.
    /// </summary>
    private static readonly HashSet<string> NeverTouch =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".hg", ".svn", "src", "source", "documents", "desktop",
            "pictures", "videos", "downloads", "onedrive", "windows",
            "program files", "program files (x86)", "system32", "users",
            // Keys and sign-ins, never a cache (.kube is left out: kubectl keeps a real cache in .kubecache).
            ".ssh", ".gnupg", ".aws", ".azure"
        };

    /// <summary>
    /// Saved-password files, found at the top of a real browser profile (Chrome and Edge: Login Data; Firefox: key4.db,
    /// logins.json). App caches built on a browser engine (Teams EBWebView) keep Local State and Cookies at the top and
    /// are still caches; they keep passwords, if any, one level down. A folder holding one
    /// is the profile itself, never a cache, whatever rule pointed at it.
    /// </summary>
    private static readonly string[] ProfileMarkers =
        ["Login Data", "key4.db", "logins.json"];

    /// <summary>
    /// The macOS and Linux system directories. /usr/lib/node_modules holds
    /// globally installed packages, not a project's, and has a rebuildable name.
    /// Kept apart from <see cref="NeverTouch"/> because on Windows several of
    /// these are ordinary folder names: D:\dev\app\node_modules is a project.
    /// </summary>
    private static readonly HashSet<string> NeverTouchUnix =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "usr", "etc", "opt", "sbin", "system", "library", "applications",
            "nix", "snap", "proc", "sys", "dev", "boot"
        };

    /// <summary>
    /// A path this shallow is a drive root or a top-level profile folder. The
    /// segment count is a blunt instrument on purpose: any rule that lets a
    /// shallower path through has to be wrong about something very large.
    /// macOS and Linux paths have no drive segment, so the same depth is one
    /// fewer: C:\Users\bob\.npm and /home/bob/.npm are the same place.
    /// </summary>
    private static StringComparison PathComparison => OperatingSystem.IsLinux()
        ? StringComparison.Ordinal
        : StringComparison.OrdinalIgnoreCase;

    private static int MinimumPathSegments => OperatingSystem.IsWindows() ? 4 : 3;

    /// <summary>
    /// Folders whose contents are disposable but which must themselves keep
    /// existing. Windows does not recreate %TEMP%, and programs that expect it
    /// fail when it is gone, so it is never removed or moved whole; its own
    /// age-limited command (files older than a week) is the way to clear it.
    /// </summary>
    private static readonly HashSet<string> KeepFolderItself = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows-temp"
    };

    /// <summary>Whether this location's folder must stay and only old files in it may go (Temp).</summary>
    public static bool KeepsFolderItself(string locationId) => KeepFolderItself.Contains(locationId);

    public static CleanupVerdict Evaluate(ArtifactLocation location, string resolvedPath)
    {
        ArgumentNullException.ThrowIfNull(location);

        if (KeepFolderItself.Contains(location.Id))
        {
            return new CleanupVerdict
            {
                Eligibility = CleanupEligibility.NotOffered,
                Reason = $"{location.DisplayName}: the folder itself must stay, so it is never removed whole. " +
                         "Use the command shown, which removes only files older than a week."
            };
        }

        // Known locations live under the profile, with one narrow exception: Steam keeps its shader cache
        // inside its own library (Program Files or another drive). Only a Steam location whose folder is
        // exactly steamapps\shadercache passes; the network, normalisation and depth rules still apply.
        var structural = IsSteamShaderCache(location, resolvedPath)
            ? CheckPathOutsideProfile(resolvedPath)
            : CheckPath(resolvedPath, allowProjectArtifactOutsideProfile: false);
        if (structural is not null) return structural;

        // Model weights, virtual disks, installed toolchains and IDE data are
        // not caches, whatever their size.
        if (!location.RegeneratesAutomatically)
        {
            return new CleanupVerdict
            {
                Eligibility = CleanupEligibility.NotOffered,
                Reason = $"{location.DisplayName} does not rebuild by itself, so it is not offered."
            };
        }

        return new CleanupVerdict
        {
            Eligibility = CleanupEligibility.Eligible,
            Reason = $"{location.DisplayName} is a cache and is rebuilt on next use."
        };
    }

    public static CleanupVerdict Evaluate(ProjectArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);

        var structural = CheckPath(artifact.ArtifactPath, allowProjectArtifactOutsideProfile: true);
        if (structural is not null) return structural;

        var name = Path.GetFileName(artifact.ArtifactPath.TrimEnd(Path.DirectorySeparatorChar));

        if (!RebuildableArtifacts.Contains(name) && !DevStorage.Core.Scanning.ProjectScanner.IsVirtualEnvironment(artifact.ArtifactPath))
        {
            return new CleanupVerdict
            {
                Eligibility = CleanupEligibility.NotOffered,
                Reason = $"'{name}' is not a directory that rebuilds by itself."
            };
        }

        if (EngineArtifacts.Contains(name))
        {
            var project = Path.GetDirectoryName(artifact.ArtifactPath.TrimEnd(Path.DirectorySeparatorChar));
            if (project is null || !DevStorage.Core.Scanning.ProjectScanner.IsArtifact(artifact.ArtifactPath, project))
                return new CleanupVerdict { Eligibility = CleanupEligibility.NotOffered, Reason = $"'{name}' is not beside a Unity or Unreal project file." };
            // Unity keeps this file while the project is open in the editor.
            if (File.Exists(Path.Combine(project, "Temp", "UnityLockfile")))
                return new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Unity has this project open. Close the project in Unity first." };
        }

        return new CleanupVerdict
        {
            Eligibility = CleanupEligibility.Eligible,
            Reason = $"{name} rebuilds from the project's manifest or a build step."
        };
    }

    private static bool IsSteamShaderCache(ArtifactLocation location, string path) =>
        (location.Id == "steam-shadercache" || location.Id.StartsWith("steam-shadercache:", StringComparison.Ordinal)) &&
        path.TrimEnd(Path.DirectorySeparatorChar).EndsWith(
            Path.DirectorySeparatorChar + "steamapps" + Path.DirectorySeparatorChar + "shadercache", StringComparison.OrdinalIgnoreCase);

    /// <summary>The path rules for a known folder outside the profile: everything but the profile and name rules.</summary>
    private static CleanupVerdict? CheckPathOutsideProfile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return Refuse("Network, device and extended-length paths are never removed.");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return Refuse("The path could not be resolved."); }
        if (!string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), path.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return Refuse("The path is not already absolute and normalised.");
        return full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length < 3
            ? Refuse($"'{full}' is too close to the drive root to remove.")
            : null;
    }

    /// <summary>Rules that apply to any path, whatever it claims to be.</summary>
    private static CleanupVerdict? CheckPath(string? path, bool allowProjectArtifactOutsideProfile)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Refuse("No path was given.");

        // Network shares, device paths and extended-length paths all start this
        // way. A share belongs to another machine and is never ours to delete
        // from; the others turn off the normalisation these checks depend on.
        // Caught here rather than by the segment rules, which a UNC path walks
        // straight past because its last segment looks ordinary.
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal))
        {
            return Refuse("Network, device and extended-length paths are never removed.");
        }

        string full;

        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refuse("The path could not be resolved.");
        }

        // A path that resolves differently to the one supplied has traversal in
        // it, and is refused rather than normalised.
        if (!string.Equals(full.TrimEnd(Path.DirectorySeparatorChar),
                path.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return Refuse("The path is not already absolute and normalised.");
        }

        var segments = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        // Everything this tool knows about lives under the user's own profile.
        // Anything outside it is something else's, and not ours to delete.
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            .TrimEnd(Path.DirectorySeparatorChar);

        // A profile that is itself a drive or filesystem root (HOME=/ for some
        // service accounts) would make everything "inside" it, so it counts as
        // no profile at all.
        var profileDepth = profile.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length;
        var profileUsable = profileDepth >= (OperatingSystem.IsWindows() ? 2 : 1);

        // Compared a whole segment at a time: a bare prefix match would count
        // C:\Users\bobby as inside C:\Users\bob. Case matters on Linux, where
        // /home/Bob and /home/bob are different people.
        var insideProfile = profileUsable &&
                            full.StartsWith(profile + Path.DirectorySeparatorChar, PathComparison);

        // Strictly inside the profile is already deep enough: it is at least one
        // level below the user's own folder. Anywhere else, a shallow path is a
        // drive root or a system folder.
        if (!insideProfile && segments.Length < MinimumPathSegments)
            return Refuse($"'{full}' is too close to the drive root to remove.");

        if (!insideProfile && !(allowProjectArtifactOutsideProfile && IsUnderKnownProjectRoot(full)))
            return Refuse("The path is outside your user profile.");

        // The never-touch names are checked below the profile only. Checking the
        // whole path refused everything, because every profile path contains
        // "Users" — a rule strict enough to block the feature entirely, which is
        // a bug rather than caution.
        var checkFrom = insideProfile ? profileDepth : 0;

        foreach (var segment in segments.Skip(checkFrom))
        {
            if (NeverTouch.Contains(segment) ||
                (!OperatingSystem.IsWindows() && NeverTouchUnix.Contains(segment)))
                return Refuse($"Kept to be safe: its path goes through a folder named '{segment}', and nothing inside a folder with that name is ever removed.");
        }

        try
        {
            if (Directory.Exists(full) && ProfileMarkers.Any(m => File.Exists(Path.Combine(full, m))))
                return Refuse("This folder is a browser profile (passwords, cookies), not a cache.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        return null;
    }

    /// <summary>
    /// Projects often live outside the profile, on another drive. Those are
    /// allowed, but only ever through the project artifact rules above, which
    /// require a recognised rebuildable directory name.
    /// </summary>
    private static bool IsUnderKnownProjectRoot(string full) =>
        RebuildableArtifacts.Contains(
            Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)));

    /// <summary>
    /// The path rules alone (no network or device paths, not too shallow, inside the
    /// profile, no never-touch names), without requiring the item to regenerate. For
    /// actions that remove nothing, such as transparent compression. Null when allowed.
    /// </summary>
    public static CleanupVerdict? StructuralRefusal(string path) => CheckPath(path, allowProjectArtifactOutsideProfile: false);

    private static CleanupVerdict Refuse(string reason) => new()
    {
        Eligibility = CleanupEligibility.Refused,
        Reason = reason
    };
}
