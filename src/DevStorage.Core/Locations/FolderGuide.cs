using DevStorage.Core.Engine;
using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

public enum FolderVerdict
{
    /// <summary>Rebuilds by itself when needed: safe to clear.</summary>
    SafeToClear,
    /// <summary>Belongs to a program or tool: remove it through that, not by deleting.</summary>
    UseItsTool,
    /// <summary>The person's own files: only they can decide.</summary>
    Yours,
    /// <summary>Windows needs it: never delete by hand.</summary>
    LeaveAlone
}

/// <summary>What a folder is, in plain words, and the right way to deal with it.</summary>
public sealed record FolderExplanation(string Title, string What, FolderVerdict Verdict);

/// <summary>
/// "What is this folder?" for a folder on the drive map. The question people
/// search for most, answered from what the app knows: the caches and tools it
/// scans (by their exact paths), then common Windows, personal and project
/// folders by name and place. Unknown folders get no answer rather than a
/// guess. Words go through <see cref="Wording.Say"/> so the window can translate.
/// </summary>
public static class FolderGuide
{
    public static FolderExplanation? Explain(string path, IReadOnlyList<ArtifactLocation> locations, IPathResolver resolver,
        Wording.Say? say = null)
    {
        say ??= Wording.English;
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

        // 1. A cache or tool the app knows, by its exact folder.
        foreach (var l in locations)
        {
            if (resolver.Resolve(l.PathTemplate) is not { } resolved) continue;
            var known = Path.GetFullPath(resolved).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(known, full, StringComparison.OrdinalIgnoreCase)) continue;
            return l.RegeneratesAutomatically
                ? new(l.DisplayName, say("A cache that rebuilds by itself when needed. Clear it from What is using space."), FolderVerdict.SafeToClear)
                : new(l.DisplayName, say("{0} is removed by the program that made it, so nothing it needs breaks; What is using space shows how.", l.DisplayName), FolderVerdict.UseItsTool);
        }

        var name = Path.GetFileName(full);
        var parent = Path.GetFileName(Path.GetDirectoryName(full) ?? "");
        var isDriveTop = Path.GetDirectoryName(full) is { } p && Path.GetPathRoot(full) is { } root
                         && string.Equals(p.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        bool Is(string n) => string.Equals(name, n, StringComparison.OrdinalIgnoreCase);
        bool ParentIs(string n) => string.Equals(parent, n, StringComparison.OrdinalIgnoreCase);

        // 2. Windows' own folders.
        if (isDriveTop && Is("Windows"))
            return new(name, say("Windows itself. Never delete anything here by hand; Disk Cleanup and Settings > Storage remove what can go."), FolderVerdict.LeaveAlone);
        if (Is("WinSxS"))
            return new(name, say("Windows' store of system components. It looks bigger than it is, because many files are shared with the rest of Windows. Only Disk Cleanup should reduce it."), FolderVerdict.LeaveAlone);
        if (Is("Installer") && ParentIs("Windows"))
            return new(name, say("Windows keeps these to repair and uninstall programs. Deleting them can make programs impossible to remove."), FolderVerdict.LeaveAlone);
        if (Is("SoftwareDistribution"))
            return new(name, say("Windows Update's working folder. Disk Cleanup removes old update downloads."), FolderVerdict.UseItsTool);
        if (Is("Temp") && (ParentIs("Local") || ParentIs("Windows")))
            return new(name, say("Temporary files. Windows clears them with Temporary files in Settings > Storage."), FolderVerdict.UseItsTool);
        if (Is("$Recycle.Bin"))
            return new(name, say("The Recycle Bin. Look inside before emptying it: emptying cannot be undone."), FolderVerdict.UseItsTool);
        if (Is("System Volume Information"))
            return new(name, say("Restore points and Windows' own records. It cannot be opened; System Protection in Control Panel sets how much it may use."), FolderVerdict.LeaveAlone);
        if (isDriveTop && (Is("Recovery") || Is("$WinREAgent") || Is("Config.Msi") || Is("PerfLogs")))
            return new(name, say("Used by Windows for recovery, installs or logs. Leave it to Windows."), FolderVerdict.LeaveAlone);
        if (isDriveTop && (Is("Program Files") || Is("Program Files (x86)")))
            return new(name, say("Installed programs. Remove a program from Installed apps, never by deleting its folder."), FolderVerdict.UseItsTool);
        if (isDriveTop && Is("ProgramData"))
            return new(name, say("Settings and data that programs share between all users. Remove the programs instead of their folders here."), FolderVerdict.UseItsTool);
        if (isDriveTop && Is("Users"))
            return new(name, say("Everyone's personal folders on this PC. Open your own to see what is using space."), FolderVerdict.Yours);

        // 3. Inside a user profile.
        if (Is("AppData") && !isDriveTop)
            return new(name, say("A hidden folder where apps keep their settings and caches. Open its folders to see which app uses the space."), FolderVerdict.UseItsTool);
        if (ParentIs("AppData") && (Is("Local") || Is("LocalLow") || Is("Roaming")))
            return new(name, say("Where apps keep settings and caches, one folder per app. Remove an app's data by uninstalling it or with its own settings."), FolderVerdict.UseItsTool);
        if (Is("Packages") && ParentIs("Local"))
            return new(name, say("Data of apps from the Microsoft Store. Reset or uninstall an app in Settings > Apps to clear it."), FolderVerdict.UseItsTool);
        if (Is("Downloads") || Is("Documents") || Is("Pictures") || Is("Videos") || Is("Music") || Is("Desktop"))
            return new(name, say("Your own files. Only you know what to keep; Largest files here and Find duplicates here help you decide."), FolderVerdict.Yours);
        if (name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) && !isDriveTop)
            return new(name, say("Your OneDrive folder. Windows extras can keep files you rarely use in the cloud only, without deleting them."), FolderVerdict.Yours);

        // 4. Inside projects.
        if (Is("node_modules"))
            return new(name, say("JavaScript packages for one project. They can go when you are not working on it; npm install brings them back."), FolderVerdict.SafeToClear);
        if (Is(".git"))
            return new(name, say("The project's full history. Never delete it unless the whole project can go."), FolderVerdict.LeaveAlone);
        if (Is("__pycache__") || Is(".pytest_cache") || Is(".gradle") || Is(".next") || Is(".nuxt") || Is(".turbo") || Is(".parcel-cache"))
            return new(name, say("A cache for one project that rebuilds itself the next time the project runs."), FolderVerdict.SafeToClear);
        if (Is(".venv") || Is("venv"))
            return new(name, say("A Python environment for one project. It can be made again from the project's requirements, which takes a while."), FolderVerdict.UseItsTool);

        return null;
    }
}
