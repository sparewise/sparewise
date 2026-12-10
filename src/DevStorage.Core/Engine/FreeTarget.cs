namespace DevStorage.Core.Engine;

/// <summary>
/// "Free 20 GB for me": which caches to clear to reach an amount, clearing as little as possible.
/// Only caches that rebuild by themselves are ever offered here; the caller passes those alone.
/// </summary>
public static class FreeTarget
{
    /// <summary>
    /// Picks caches until <paramref name="targetBytes"/> is reached. When one cache alone covers
    /// what is still needed, the smallest such cache is taken and picking stops, so asking for
    /// 2 GB never empties a 30 GB cache when a 3 GB one would do. Otherwise the largest goes first.
    /// Returns the chosen ids in the order chosen; the total may fall short when there is not enough.
    /// </summary>
    public static IReadOnlyList<string> Choose(IEnumerable<(string Id, long Bytes)> caches, long targetBytes)
    {
        var left = caches.Where(c => c.Bytes > 0).ToList();
        var chosen = new List<string>();
        var remaining = targetBytes;

        while (remaining > 0 && left.Count > 0)
        {
            var enough = left.Where(c => c.Bytes >= remaining).OrderBy(c => c.Bytes).ThenBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault();
            var pick = enough.Id is not null
                ? enough
                : left.OrderByDescending(c => c.Bytes).ThenBy(c => c.Id, StringComparer.Ordinal).First();

            chosen.Add(pick.Id);
            remaining -= pick.Bytes;
            left.Remove(pick);
        }

        return chosen;
    }
}
