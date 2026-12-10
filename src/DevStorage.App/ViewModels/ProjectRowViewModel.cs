using System.IO;
using DevStorage.Core.Models;

namespace DevStorage.App.ViewModels;

/// <summary>One project-local artifact (node_modules, venv, target, ...).</summary>
public sealed class ProjectRowViewModel
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => ProjectName + ", " + Kind + ", " + Size;

    private readonly ProjectArtifact _artifact;

    public ProjectRowViewModel(ProjectArtifact artifact) => _artifact = artifact;

    public ProjectArtifact Artifact => _artifact;
    public string Kind => _artifact.ArtifactKind;
    public string ProjectPath => _artifact.ProjectPath;
    public string ArtifactPath => _artifact.ArtifactPath;
    public string Size => LocationRowViewModel.FormatSize(_artifact.SizeBytes);

    /// <summary>The project folder name, which is what the user actually recognises.</summary>
    public string ProjectName
    {
        get
        {
            var name = Path.GetFileName(_artifact.ProjectPath.TrimEnd(Path.DirectorySeparatorChar));
            return string.IsNullOrEmpty(name) ? _artifact.ProjectPath : name;
        }
    }

    /// <summary>The path with when the project's own files last changed: the signal that its build output can go.</summary>
    public string PathAndAge => _artifact.ProjectLastChangedUtc is { } changed
        ? Localizer.F("{0}  ·  project last changed {1}", _artifact.ProjectPath, DescribeAge(DateTime.UtcNow - changed))
        : _artifact.ProjectPath;

    public bool IsIdleProject => _artifact.ProjectLastChangedUtc is { } c && DateTime.UtcNow - c > TimeSpan.FromDays(180);

    public string LastUsed => _artifact.LastWriteUtc is { } written
        ? $"touched {DescribeAge(DateTime.UtcNow - written)}"
        : string.Empty;

    /// <summary>
    /// These directories all rebuild from a lockfile or a build step, so a raw
    /// delete is honest here in a way it would not be for model weights.
    /// </summary>
    public string CleanupCommand => $"rmdir /s /q \"{_artifact.ArtifactPath}\"";

    private static string DescribeAge(TimeSpan since) => since.TotalDays switch
    {
        < 1 => Localizer.T("today"),
        < 2 => Localizer.T("yesterday"),
        < 30 => Localizer.F("{0} days ago", (int)since.TotalDays),
        < 60 => Localizer.T("a month ago"),
        < 365 => Localizer.N((int)(since.TotalDays / 30), "{0} month ago", "{0} months ago"),
        < 730 => Localizer.T("a year ago"),
        _ => Localizer.N((int)(since.TotalDays / 365), "{0} year ago", "{0} years ago")
    };
}
