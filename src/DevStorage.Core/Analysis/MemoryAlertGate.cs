namespace DevStorage.Core.Analysis;

/// <summary>
/// When to warn that memory is running low: once when it becomes short, not every minute while it
/// stays short, and not again until it has recovered (had room again) and at least an hour has passed.
/// Silence beats nagging: a warning that repeats gets turned off.
/// </summary>
public sealed class MemoryAlertGate
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromHours(1);

    private bool _armed = true;
    private DateTime? _lastUtc;

    /// <summary>True when this reading should raise a warning.</summary>
    public bool ShouldWarn(MemoryPressure pressure, DateTime nowUtc)
    {
        if (pressure == MemoryPressure.Plenty) { _armed = true; return false; }
        if (pressure != MemoryPressure.Short || !_armed) return false;
        if (_lastUtc is { } last && nowUtc - last < MinimumInterval) return false;
        _armed = false;
        _lastUtc = nowUtc;
        return true;
    }
}
