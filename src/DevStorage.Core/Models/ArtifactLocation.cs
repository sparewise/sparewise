namespace DevStorage.Core.Models;

/// <summary>
/// A known developer/AI artifact directory. This table is the product: it is data,
/// not logic, which is why it can grow without touching the scanner.
/// </summary>
/// <param name="Id">Stable identifier, used as the SQLite key. Never renamed.</param>
/// <param name="PathTemplate">
/// Path containing %ENVVAR% tokens, resolved by <see cref="PathResolver"/>.
/// </param>
/// <param name="CleanupCommand">
/// The tool's own cleanup command, or null when no safe command exists.
/// A null here is a correct answer, not a gap to be filled.
/// </param>
/// <param name="RegeneratesAutomatically">
/// True when the directory is a pure cache that the tool rebuilds on next use.
/// Only these may be offered a raw rmdir.
/// </param>
public sealed record ArtifactLocation(
    string Id,
    string DisplayName,
    ArtifactCategory Category,
    string PathTemplate,
    string? CleanupCommand = null,
    bool RegeneratesAutomatically = false,
    string? DocsUrl = null);
