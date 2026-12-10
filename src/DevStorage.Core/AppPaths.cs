namespace DevStorage.Core;

/// <summary>
/// Where the tool keeps its own files: scan history, the log, and the probe
/// that measures whether access times are recorded.
///
/// On Windows that is %LocalAppData%\DevStorage, as it always was. On macOS
/// and Linux it is derived from the same home folder the scan reads. .NET's
/// own answer on macOS comes from the system's user database and ignores HOME,
/// while the home folder the scan uses honours it, so under sudo -E, in a
/// container or in CI the tool scanned one home and wrote into another.
/// </summary>
public static class AppPaths
{
    public static string DataDirectory
    {
        get
        {
            // An absolute override, for tests and portable use. A relative one is
            // ignored rather than resolved against whatever the working folder is.
            var overridden = Environment.GetEnvironmentVariable("DEVSTORAGE_DATA_DIR");
            if (!string.IsNullOrEmpty(overridden) && Path.IsPathRooted(overridden))
                return overridden;

            return PlatformDefault;
        }
    }

    /// <summary>The folder used when no override is set: the place this platform keeps per-user app data.</summary>
    public static string PlatformDefault
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevStorage");
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (OperatingSystem.IsMacOS())
                return Path.Combine(home, "Library", "Application Support", "DevStorage");

            // XDG: an absolute XDG_DATA_HOME wins; a relative one is invalid
            // under the specification and is ignored.
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var dataHome = !string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg)
                ? xdg
                : Path.Combine(home, ".local", "share");

            return Path.Combine(dataHome, "DevStorage");
        }
    }
}
