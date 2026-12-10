using DevStorage.Core.Analysis;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;

namespace DevStorage.Core.Advice;

/// <summary>How sure the recoverable figure is.</summary>
public enum Certainty
{
    /// <summary>Measured directly. Removing it frees this much.</summary>
    Measured,

    /// <summary>Derived rather than measured, such as duplicate packages.</summary>
    Estimated,

    /// <summary>Cannot be known from outside, such as free space inside a vhdx.</summary>
    Unknown
}

/// <summary>What it costs to undo.</summary>
public enum Reversibility
{
    /// <summary>Rebuilds by itself. The cost is a slower next build.</summary>
    RebuildsAutomatically,

    /// <summary>Has to be fetched again: time and bandwidth.</summary>
    Redownloadable,

    /// <summary>Changes something that cannot simply be redone.</summary>
    NotReversible
}

public sealed record StorageAction
{
    public required string Title { get; init; }
    public required string Detail { get; init; }

    /// <summary>Null when the amount genuinely cannot be known in advance.</summary>
    public required long? RecoverableBytes { get; init; }

    public required Certainty Certainty { get; init; }
    public required Reversibility Reversibility { get; init; }
    public required IReadOnlyList<string> Steps { get; init; }

    /// <summary>
    /// Ranking weight. Size alone would put a virtual disk, whose recoverable
    /// amount is unknown and whose handling is fiddly, above a cache that can be
    /// cleared in one command. Discounting by certainty and by what it costs to
    /// undo puts the easy wins first, which is what someone actually wants from
    /// a list of suggestions.
    /// </summary>
    public double Score =>
        (RecoverableBytes ?? 0) *
        Certainty switch { Certainty.Measured => 1.0, Certainty.Estimated => 0.7, _ => 0.4 } *
        Reversibility switch
        {
            Reversibility.RebuildsAutomatically => 1.0,
            Reversibility.Redownloadable => 0.6,
            _ => 0.3
        };
}

/// <summary>
/// Turns findings into a short ranked list of things worth doing.
///
/// The tool produces a dozen numbers and, until now, no recommendation. Someone
/// looking at 183 GB of findings still has to decide what to do first, which is
/// the part that actually takes effort.
///
/// Nothing here invents a figure. An action whose recoverable amount cannot be
/// known says so and is ranked accordingly rather than being left out, because
/// the largest single lever on a developer machine is usually exactly that case.
/// </summary>
public static class ActionPlanner
{
    /// <summary>Below this an action is not worth anyone's attention.</summary>
    public const long MinimumWorthReporting = 512L * 1024 * 1024;

    public static IReadOnlyList<StorageAction> Plan(
        IReadOnlyList<ScanResult> results,
        IReadOnlyList<ArtifactLocation> locations,
        IReadOnlyList<VirtualDisk> virtualDisks,
        NodeModulesReport? nodeModules = null,
        PythonEnvironmentReport? pythonEnvironments = null,
        IReadOnlyList<DuplicateSet>? duplicateFiles = null,
        Wording.Say? say = null)
    {
        // Titles and details are said in the reader's language; commands stay as typed.
        say ??= Wording.English;
        var actions = new List<StorageAction>();

        actions.AddRange(CacheActions(results, locations, say));
        actions.AddRange(VirtualDiskActions(virtualDisks, say));

        if (nodeModules is { RecoverableBytes: > 0 })
        {
            actions.Add(new StorageAction
            {
                Title = say("Share one copy of each npm package"),
                Detail = say("{0} package versions are installed more than once across {1} projects. A store such as pnpm keeps one copy and links the rest.",
                    nodeModules.Duplicates.Count, nodeModules.ProjectsExamined),
                RecoverableBytes = nodeModules.RecoverableBytes,
                Certainty = Certainty.Estimated,
                Reversibility = Reversibility.RebuildsAutomatically,
                Steps =
                [
                    "npm install -g pnpm",
                    "pnpm install   (in each project, instead of npm install; pnpm keeps one copy per version and links it)"
                ]
            });
        }

        if (pythonEnvironments is { RecoverableBytes: > 0 })
        {
            actions.Add(new StorageAction
            {
                Title = say("Reuse Python environments instead of duplicating them"),
                Detail = say("{0} virtual environments hold copies of the same distributions.", pythonEnvironments.EnvironmentsExamined),
                RecoverableBytes = pythonEnvironments.RecoverableBytes,
                Certainty = Certainty.Estimated,
                Reversibility = Reversibility.Redownloadable,
                Steps =
                [
                    "uv venv, then: uv pip install -r requirements.txt   (uv links from one shared cache instead of copying)"
                ]
            });
        }

        if (duplicateFiles is { Count: > 0 })
        {
            var recoverable = duplicateFiles.Sum(d => d.RecoverableBytes);

            actions.Add(new StorageAction
            {
                Title = say("Remove models saved twice by different AI tools"),
                Detail = say("{0} files are byte-identical copies in more than one place.", duplicateFiles.Count),
                RecoverableBytes = recoverable,
                Certainty = Certainty.Measured,
                Reversibility = Reversibility.Redownloadable,
                Steps = [say("Review the duplicates and keep one copy of each.")]
            });
        }

        return actions
            .Where(a => a.RecoverableBytes is null || a.RecoverableBytes >= MinimumWorthReporting)
            .OrderByDescending(a => a.Score)
            .ThenByDescending(a => a.RecoverableBytes ?? 0)
            .ToList();
    }

    private static IEnumerable<StorageAction> CacheActions(
        IReadOnlyList<ScanResult> results,
        IReadOnlyList<ArtifactLocation> locations,
        Wording.Say say)
    {
        foreach (var result in results.Where(r => r.Exists && r.SizeBytes > 0))
        {
            var location = locations.FirstOrDefault(l => l.Id == result.LocationId);
            if (location is null) continue;

            // Only caches. Anything that does not rebuild by itself is a
            // decision for the user, not something to put at the top of a list
            // of suggestions.
            if (!location.RegeneratesAutomatically) continue;

            // Temp rebuilds by itself but is never removed whole: only its files older than a week go (Windows junk,
            // which states their size). Listed here it read "15.1 GB" with a command that frees 0.7 GB.
            if (Cleanup.CleanupSafety.KeepsFolderItself(location.Id)) continue;

            var command = Scanning.CleanupCommandBuilder.For(location, result.ResolvedPath);

            // A tool's own command that keeps part of the folder: the size is what it could free at most, not what it
            // will (pnpm keeps what projects use, Cypress its current version).
            var keeps = location.Id switch
            {
                "pnpm-store" => say("the packages your projects still use"),
                "cypress-cache" => say("the Cypress version your projects use"),
                _ => null
            };

            yield return new StorageAction
            {
                Title = say("Clear the {0}", say(location.DisplayName)),
                Detail = keeps is null
                    ? say("{0:N0} files. It is rebuilt the next time the tool runs.", result.FileCount)
                    : say("Up to this much: its own command keeps {0}, so it frees less.", keeps),
                RecoverableBytes = result.SizeBytes,
                Certainty = keeps is null ? Certainty.Measured : Certainty.Estimated,
                Reversibility = Reversibility.RebuildsAutomatically,
                Steps = command is null ? [] : [command.Command]
            };
        }
    }

    private static IEnumerable<StorageAction> VirtualDiskActions(IReadOnlyList<VirtualDisk> disks, Wording.Say say)
    {
        foreach (var disk in disks.Where(d => !d.IsSparse && d.OnDiskBytes >= MinimumWorthReporting))
        {
            var advice = VirtualDiskAdvisor.Advise(disk);

            yield return new StorageAction
            {
                Title = say("Compact {0}", Path.GetFileName(disk.Path)),
                Detail = say("The file occupies {0} and never shrinks on its own. How much comes back depends on how much is free inside it, which cannot be measured from outside.",
                    Format(disk.OnDiskBytes)),

                // Deliberately null. The footprint is known; the recoverable
                // amount is not, and using the footprint as the estimate would
                // promise the whole disk.
                RecoverableBytes = null,
                Certainty = Certainty.Unknown,
                Reversibility = Reversibility.NotReversible,
                Steps = advice.Steps
            };
        }
    }

    private static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }

        return $"{value:F1} {units[unit]}";
    }
}
