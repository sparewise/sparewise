namespace DevStorage.Core.Engine;

/// <summary>
/// Proposes the least destructive set of actions that frees a target amount.
///
/// A plan changes nothing. Only removable items (safety rules pass and there is
/// proof they regenerate) are considered. They are ranked by what stays freed
/// after 30 days where history knows that, and by size otherwise, so a cache
/// that is back to full size in a week does not crowd out one that stays gone.
/// </summary>
public static class Planner
{
    public static readonly TimeSpan PlanLifetime = TimeSpan.FromHours(1);

    public static Plan FreeBytes(IReadOnlyList<Item> items, long targetBytes, string undoRoot,
        Policy? policy = null, DateTime? nowUtc = null, IReadOnlyList<DevStorage.Core.Analysis.CacheAge>? unusedParts = null)
    {
        policy ??= Policy.Default;
        var now = nowUtc ?? DateTime.UtcNow;

        var candidates = items
            .Where(i => i.Removable && !IsExcluded(i.Path, policy) && i.Bytes > 0)
            .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .ToList();

        // Clear as little as possible: when one cache covers what is still needed, the smallest such
        // cache is taken (asking for 2 GB never empties a 30 GB cache when a 3 GB one would do).
        // Caches history says are back to full size within the month are used only if the rest
        // does not reach the target, so what is freed stays freed.
        // Within what stays freed, cheap space comes first: what the computer rebuilds offline, or what has
        // not been used for a month, before package caches the next build would have to download again.
        var lasting = candidates.Where(i => i.LastingSaving30Days is not 0).ToList();
        var regrowing = candidates.Where(i => i.LastingSaving30Days is 0).ToList();
        var chosenIds = new List<string>();

        // Cheapest of all: the unused part of a package cache. Nothing is downloaded again unless a project ever asks
        // for that old version, and what projects use stays. Only on the undo window's drive, where it is a rename.
        var partSteps = new List<PlanStep>();
        foreach (var part in (unusedParts ?? []).Where(p => DevStorage.Core.Analysis.CacheStaleness.PartlyClearable.Contains(p.LocationId) && p.StaleBytes > 0)
                     .Where(p => !IsExcluded(p.Path, policy) && DevStorage.Core.Cleanup.UndoWindow.CanHoldFrom(p.Path, undoRoot))
                     .OrderByDescending(p => p.StaleBytes))
        {
            if (partSteps.Sum(s => s.Bytes) >= targetBytes) break;
            partSteps.Add(Removals.UnusedPartOf(part) with { Action = ActionKind.Hold });
        }
        // A cache whose unused part is taken is not also taken whole: that would count the same bytes twice.
        var partPaths = partSteps.Select(s => System.IO.Path.GetFullPath(s.Path).TrimEnd(System.IO.Path.DirectorySeparatorChar)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The same folder, or one inside the other (the pip cache and its http folder): both hold the same files.
        static bool Overlaps(string a, string b) =>
            a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith(b + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            b.StartsWith(a + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        candidates = candidates.Where(i => System.IO.Path.GetFullPath(i.Path).TrimEnd(System.IO.Path.DirectorySeparatorChar) is var p && !partPaths.Any(q => Overlaps(p, q))).ToList();
        lasting = lasting.Where(candidates.Contains).ToList();
        regrowing = regrowing.Where(candidates.Contains).ToList();
        var fromParts = partSteps.Sum(s => s.Bytes);

        foreach (var tier in new[] { lasting.Where(i => i.IsCheapToFree(now)), lasting.Where(i => !i.IsCheapToFree(now)), regrowing })
        {
            var stillNeeded = targetBytes - fromParts - candidates.Where(i => chosenIds.Contains(i.Id)).Sum(i => i.Bytes);
            if (stillNeeded <= 0) break;
            chosenIds.AddRange(FreeTarget.Choose(tier.Select(i => (i.Id, i.Bytes)), stillNeeded));
        }
        var chosen = chosenIds.Select(id => candidates.First(i => i.Id == id)).ToList();

        // Spares: a second set that reaches the target on its own, chosen the same way, run only when
        // the first moved less (a program had files open). Found in the VM: "free 5MB" chose the Edge
        // cache while Edge ran, and a free npm cache that would have reached the goal was never tried.
        var rest = candidates.Where(i => !chosenIds.Contains(i.Id)).ToList();
        var spareIds = chosen.Count == 0 ? [] : FreeTarget.Choose(rest.Where(i => i.LastingSaving30Days is not 0).Select(i => (i.Id, i.Bytes)), targetBytes).ToList();
        var spareNeeded = targetBytes - rest.Where(i => spareIds.Contains(i.Id)).Sum(i => i.Bytes);
        if (chosen.Count > 0 && spareNeeded > 0)
            spareIds.AddRange(FreeTarget.Choose(rest.Where(i => i.LastingSaving30Days is 0).Select(i => (i.Id, i.Bytes)), spareNeeded));
        var spares = spareIds.Select(id => rest.First(i => i.Id == id)).ToHashSet();

        // An agent's plan is checked against the person's cap with spares counted, so spares that would
        // push it over are dropped rather than turning an allowed request into a refused one.
        if (policy.AllowUnattendedReversible)
        {
            var room = policy.MaxUnattendedBytes - chosen.Sum(i => i.Bytes);
            spares = spares.OrderBy(i => i.Bytes).TakeWhile(i => (room -= i.Bytes) >= 0).ToHashSet();
        }

        var steps = new List<PlanStep>(partSteps);

        foreach (var item in chosen.Concat(spares))
        {
            // Set aside wherever it is a rename: the undo folder's drive, or another fixed drive with its own folder.
            var sameVolume = DevStorage.Core.Cleanup.UndoWindow.CanHoldFrom(item.Path, undoRoot);

            steps.Add(new PlanStep
            {
                ItemId = item.Id,
                Name = item.Name,
                Path = item.Path,
                Bytes = item.Bytes,
                // Hold is instant and undoable only on the same volume.
                Action = sameVolume ? ActionKind.Hold : ActionKind.Recycle,
                Reason = item.Proofs.First(p => p.Kind == RestoreProofKind.Regenerates).Detail,
                OnlyIfShort = spares.Contains(item)
            });
        }

        return new Plan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedUtc = now,
            ExpiresUtc = now + PlanLifetime,
            TargetBytes = targetBytes,
            Steps = steps
        };
    }

    /// <summary>
    /// Emulator and simulator images: disk images that are written whenever they
    /// run. Compressing one loses nothing (Windows decompresses a file when it is
    /// written) but makes the next launch stall while gigabytes decompress.
    /// Virtual machines and WSL disks are already excluded as Containers.
    /// </summary>
    private static readonly HashSet<string> NeverCompress = new(StringComparer.OrdinalIgnoreCase)
    {
        "android-avd", "ios-simulators"
    };

    /// <summary>A folder unused this long is cold enough to compress without churn.</summary>
    public static readonly TimeSpan DefaultMinimumIdle = TimeSpan.FromDays(30);

    /// <summary>
    /// Proposes compressing cold, compressible items: the one action that frees
    /// space immediately while removing nothing.
    ///
    /// Model weights and container disks are skipped (already compressed, or
    /// written constantly). An item with no known last-use date is not assumed
    /// cold. Each candidate is sampled through <paramref name="savingFraction"/>
    /// and kept only if the sample shows at least the worthwhile minimum.
    /// </summary>
    public static Plan CompressCold(IReadOnlyList<Item> items, Func<string, double> savingFraction,
        Policy? policy = null, TimeSpan? minimumIdle = null, DateTime? nowUtc = null, int parallel = 4)
    {
        policy ??= Policy.Default;
        var now = nowUtc ?? DateTime.UtcNow;
        var idle = minimumIdle ?? DefaultMinimumIdle;
        var steps = new List<PlanStep>();

        var candidates = items.OrderByDescending(i => i.Bytes).Where(item =>
            item.Category is not (Models.ArtifactCategory.AiModels or Models.ArtifactCategory.Containers)
            && !NeverCompress.Contains(item.Id)
            && item.LastUsedUtc is { } used && now - used >= idle
            && !IsExcluded(item.Path, policy)
            && Cleanup.CleanupSafety.StructuralRefusal(item.Path) is null).ToList();

        // Sampling opens files, and a cache of many small ones takes seconds each; one after another this took
        // over eight minutes on a developer PC. A few at a time keeps the disk busy without swamping it.
        var fractions = new double[candidates.Count];
        Parallel.For(0, candidates.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallel) },
            i => fractions[i] = savingFraction(candidates[i].Path));

        for (var c = 0; c < candidates.Count; c++)
        {
            var item = candidates[c];
            var used = item.LastUsedUtc!.Value;
            var fraction = fractions[c];
            if (fraction < Compression.WofCompressor.MinimumWorthwhileSaving) continue;

            steps.Add(new PlanStep
            {
                ItemId = item.Id,
                Name = item.Name,
                Path = item.Path,
                Bytes = item.Bytes,
                Action = ActionKind.Compress,
                FreesNowBytes = (long)(item.Bytes * fraction),
                Reason = $"Not used since {used:yyyy-MM-dd}; a sample shrinks by about {fraction:P0}. " +
                         "Files stay where they are and open as normal."
            });
        }

        return new Plan
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedUtc = now,
            ExpiresUtc = now + PlanLifetime,
            TargetBytes = 0,
            Steps = steps
        };
    }

    /// <summary>True when a never-touch entry protects this folder: it is one, lies inside one, or holds one.</summary>
    public static bool IsExcluded(string path, Policy policy) =>
        policy.ExcludedPaths.Any(excluded => ExclusionMatches(excluded, path) || HoldsExcluded(path, excluded));

    /// <summary>
    /// A folder that holds a never-touch folder is not touched either: setting it aside or recycling it would take
    /// the protected folder along. Compared folder by folder: the folder holds a match when its names fit the
    /// entry's first names and the entry goes deeper (for a pattern, * and ? within a name; ** fits anything after).
    /// A pattern starting with ** could be anywhere, so for it only the folders it matches are protected; otherwise
    /// every clean-up would be blocked.
    /// </summary>
    public static bool HoldsExcluded(string path, string excluded)
    {
        var sepChar = System.IO.Path.DirectorySeparatorChar;
        var entry = excluded.Replace('/', sepChar).TrimEnd(sepChar);
        if (entry.StartsWith("**", StringComparison.Ordinal)) return false;
        var names = entry.Split(sepChar);
        var holder = System.IO.Path.GetFullPath(path).TrimEnd(sepChar).Split(sepChar);

        for (var i = 0; i < holder.Length; i++)
        {
            if (i >= names.Length) return false;   // the folder is the entry or inside it: ExclusionMatches' case
            if (names[i] == "**") return true;
            if (!NameFits(names[i], holder[i])) return false;
        }
        return names.Length > holder.Length;
    }

    private static bool NameFits(string name, string actual) =>
        IsPattern(name)
            ? System.Text.RegularExpressions.Regex.IsMatch(actual,
                "^" + System.Text.RegularExpressions.Regex.Escape(name).Replace(@"\*", "[^\\\\/]*").Replace(@"\?", "[^\\\\/]") + "$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            : string.Equals(name, actual, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A never-touch entry: a full path (that folder and everything in it), or a pattern with * (any characters
    /// within one folder name), ** (any number of folders) and ? (one character), such as C:\work\*\cache or
    /// **\keep-*. A pattern also protects everything inside what it matches. Patterns only ever protect more.
    /// </summary>
    public static bool ExclusionMatches(string excluded, string path)
    {
        var p = System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (!IsPattern(excluded))
        {
            var e = System.IO.Path.GetFullPath(excluded).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            return (p + System.IO.Path.DirectorySeparatorChar).StartsWith(e, StringComparison.OrdinalIgnoreCase);
        }
        return System.Text.RegularExpressions.Regex.IsMatch(p, PatternToRegex(excluded),
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    /// <summary>** (with its folder separator) is any number of folders, * any characters in one name, ? one character.</summary>
    private static string PatternToRegex(string pattern)
    {
        var sepChar = System.IO.Path.DirectorySeparatorChar;
        var sep = System.Text.RegularExpressions.Regex.Escape(sepChar.ToString());
        var text = pattern.Replace('/', sepChar).TrimEnd(sepChar);
        var regex = new System.Text.StringBuilder("^");
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var thenSep = i + 2 < text.Length && text[i + 2] == sepChar;
                regex.Append(thenSep ? "(.*" + sep + ")?" : ".*");
                i += thenSep ? 2 : 1;
            }
            else if (text[i] == '*') regex.Append("[^" + sep + "]*");
            else if (text[i] == '?') regex.Append("[^" + sep + "]");
            else regex.Append(System.Text.RegularExpressions.Regex.Escape(text[i].ToString()));
        }
        // Everything inside a matched folder is protected too.
        return regex.Append("(" + sep + ".*)?$").ToString();
    }

    public static bool IsPattern(string excluded) => excluded.IndexOfAny(['*', '?']) >= 0;

    /// <summary>Accepted as a never-touch entry: a full path, or a pattern that is rooted or starts with **.</summary>
    public static bool IsValidExclusion(string excluded) =>
        IsPattern(excluded) ? excluded.StartsWith("**", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(excluded)
                            : System.IO.Path.IsPathFullyQualified(excluded);
}
