namespace DevStorage.Tests;

/// <summary>
/// A test whose inputs only mean something on Windows, such as a drive letter.
/// Reported as skipped elsewhere rather than quietly passing, so a run on macOS
/// or Linux says plainly what it did not cover.
/// </summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute() : this("Windows paths; covered by the Windows CI job.") { }

    /// <param name="reason">Why the test only means something on Windows.</param>
    public WindowsFactAttribute(string reason)
    {
        if (!OperatingSystem.IsWindows()) Skip = reason;
    }
}

/// <inheritdoc cref="WindowsFactAttribute"/>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Windows paths; covered by the Windows CI job.";
    }
}

/// <summary>The macOS and Linux counterpart of <see cref="WindowsFactAttribute"/>.</summary>
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows()) Skip = "macOS and Linux paths; covered by those CI jobs.";
    }
}

/// <inheritdoc cref="UnixFactAttribute"/>
public sealed class UnixTheoryAttribute : TheoryAttribute
{
    public UnixTheoryAttribute()
    {
        if (OperatingSystem.IsWindows()) Skip = "macOS and Linux paths; covered by those CI jobs.";
    }
}
