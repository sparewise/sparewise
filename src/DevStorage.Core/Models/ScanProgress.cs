namespace DevStorage.Core.Models;

/// <summary>
/// Progress payload for IProgress&lt;T&gt;. Must stay cheap to construct.
/// </summary>
/// <param name="Completed">
/// The result just finished, when one was. Carrying it here lets the UI fill in
/// row by row instead of staying blank for the whole scan, which looked broken.
/// </param>
public sealed record ScanProgress(
    string CurrentItem, int Completed, int Total, ScanResult? Result = null);
