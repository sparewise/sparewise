using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using DevStorage.Core;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Simple view (the default) or detailed view. Simple shows what everyone needs:
/// the scan, what can be freed, Free space now, Delete, Reports. Detailed adds the
/// developer tools: project scans, duplicate models, command lines, virtual disks,
/// export. The choice is remembered.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where the view preference is kept; replaceable for tests.</summary>
    public string ViewSettingsPath { get; init; } = Path.Combine(AppPaths.DataDirectory, "view.json");

    [ObservableProperty]
    private bool _isDetailed;

    private bool _viewLoaded;

    /// <summary>Reads the saved preference once; simple view if none is saved.</summary>
    public void LoadViewPreference() => ApplyViewPreference(ReadViewPreference(ViewSettingsPath));

    /// <summary>The saved view, or null when none is saved; a damaged file reads as the simple view. Pure: safe on any thread.</summary>
    internal static bool? ReadViewPreference(string path)
    {
        // For UI tests: open detailed without saving, so a test run never changes the person's own preference.
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_VIEW") == "detailed") return true;
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            return doc.RootElement.TryGetProperty("detailed", out var d) && d.GetBoolean();
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal void ApplyViewPreference(bool? detailed)
    {
        if (detailed is { } value) IsDetailed = value;
        _viewLoaded = true;
    }

    partial void OnIsDetailedChanged(bool value)
    {
        if (!_viewLoaded) return;   // loading, not a choice to save

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewSettingsPath)!);
            File.WriteAllText(ViewSettingsPath, value ? """{"detailed":true}""" : """{"detailed":false}""");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not remembering a view preference is harmless.
        }
    }
}
