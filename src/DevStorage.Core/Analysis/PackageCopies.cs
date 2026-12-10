namespace DevStorage.Core.Analysis;

/// <summary>One package at one version kept again in more than one project or environment.</summary>
public sealed record PackageCopies(string Name, string Version, int Copies, long BytesEach)
{
    /// <summary>What storing it once would save: every copy after the first.</summary>
    public long ExtraBytes => BytesEach * (Copies - 1);
}

/// <summary>
/// The npm and Python duplicate reports in one shape, for the command line, the AI-assistant tools and the
/// Reports cards. The measuring is done by <see cref="NodeModulesAnalyzer"/> and <see cref="PythonEnvironmentAnalyzer"/>.
/// </summary>
public sealed record PackageCopiesReport(int Projects, int AlreadyShared, long ExtraBytes, IReadOnlyList<PackageCopies> Packages)
{
    public static PackageCopiesReport From(NodeModulesReport r) => new(r.ProjectsExamined, r.AlreadyShared, r.RecoverableBytes,
        r.Duplicates.Select(d => new PackageCopies(d.Name, d.Version, d.Copies, d.BytesPerCopy)).ToList());

    public static PackageCopiesReport From(PythonEnvironmentReport r) => new(r.EnvironmentsExamined, r.AlreadyShared, r.RecoverableBytes,
        r.Duplicates.Select(d => new PackageCopies(d.Name, d.Version, d.Copies, d.BytesPerCopy)).ToList());
}
