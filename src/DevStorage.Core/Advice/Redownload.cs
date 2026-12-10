using DevStorage.Core.Models;

namespace DevStorage.Core.Advice;

/// <summary>
/// How much of a clean-up comes back by downloading, and how much is rebuilt on this PC alone.
/// Package caches, models and containers are fetched again from the internet when a tool needs
/// them; build output, shader caches, thumbnails, temp files and logs are made again locally and
/// cost no data. Said before clearing so a person on a metered connection can choose.
/// </summary>
public static class Redownload
{
    // Graphics drivers name their shader caches by API (DxCache, GLCache, VkCache), not "shader".
    private static readonly string[] LocalWords =
        ["build", "shader", "dxcache", "glcache", "vkcache", "gpucache", "code-cache", "thumbnail", "thumbcache", "temp", "crash", "log", "sccache", "ccache", "derived", "bazel-output"];

    /// <summary>True when clearing this location costs no download: it is made again on this PC.</summary>
    public static bool IsBuiltLocally(string locationId, ArtifactCategory category)
    {
        // Downloads, whatever the word: SDK parts and editor extensions come from the internet.
        if (locationId is "android-sdk" or "vscode-extensions" or "electron-builder-cache") return false;
        // Font lists Acrobat builds from the fonts already on this PC.
        if (locationId is "acrobat-cache") return true;
        if (category is ArtifactCategory.AiModels or ArtifactCategory.Containers) return false;
        // Browser-engine caches say their kind: web pages and downloaded updates come from the internet; compiled
        // code, graphics, shaders and crash reports are made on this PC.
        if (Locations.ChromiumAppCacheProvider.KindOf(locationId) is { } kind) return kind is not ("web" or "updates" or "sitedata");
        if (category is ArtifactCategory.IdeCache or ArtifactCategory.ProjectArtifact) return true;
        // Words in the name only: ids found on disk carry a path after the first ':', and a user named Logan or a
        // folder called Templates must not make every row look rebuilt locally.
        var name = locationId.Split(':')[0];
        return LocalWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The most that could be downloaded again: only what the tools actually need comes back.</summary>
    public static long AtMostBytes(IEnumerable<(string LocationId, ArtifactCategory Category, long Bytes)> items) =>
        items.Where(i => !IsBuiltLocally(i.LocationId, i.Category)).Sum(i => i.Bytes);
}
