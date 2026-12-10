using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace DevStorage.App;

/// <summary>
/// Updates from the project's GitHub releases, through Velopack.
///
/// Off unless the build names a repository (-p:UpdateRepository=https://github.com/owner/repo),
/// so no build ever shows an update button that cannot work. Updates only
/// apply to the installed version, which Velopack manages; the portable zip
/// says so rather than pretending.
/// </summary>
public static class AppUpdates
{
    public static string? RepositoryUrl { get; } =
        typeof(AppUpdates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdateRepository")?.Value is { Length: > 0 } url ? url : null;

    /// <summary>This build can update itself at all: a repository is named and it is not the Microsoft Store copy (the Store updates that).</summary>
    public static bool Configured => RepositoryUrl is not null && !DevStorage.Core.StorePackage.IsPackaged;

    /// <summary>
    /// Updates may run: <see cref="Configured"/>, and the organization's policy (ManagedPolicy.AutomaticUpdates)
    /// does not turn them off. Every check, download and install goes through this, so a policy of Off means
    /// the app and the notification-area copy never contact the update server.
    /// </summary>
    public static bool Enabled => IsEnabled(DevStorage.Core.Engine.ManagedPolicy.Current);

    /// <summary>The same decision for a given managed policy (tests pass their own).</summary>
    public static bool IsEnabled(DevStorage.Core.Engine.ManagedPolicy managed) => Configured && managed.UpdatesAllowed;

    /// <summary>A new-issue link with the versions filled in, or null when no repository is set.</summary>
    public static string? IssueUrl(string appVersion, string osVersion, string? logText = null)
    {
        if (RepositoryUrl is null) return null;

        // Recent problems from the log, redacted; the person sees them in the form and sends only if they choose.
        var body = "What happened:\n\nWhat you expected:\n\n" +
                   DevStorage.Core.Diagnostics.FeedbackReport.Build(appVersion, osVersion, logText);

        return $"{RepositoryUrl.TrimEnd('/')}/issues/new" +
               $"?title={Uri.EscapeDataString("Problem: ")}&body={Uri.EscapeDataString(body)}";
    }

    public static UpdateManager CreateManager() =>
        new(new GithubSource(RepositoryUrl!, accessToken: null, prerelease: false));
}
