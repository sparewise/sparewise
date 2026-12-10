namespace DevStorage.Core.Locations;

/// <summary>
/// How to remove things that are installed software rather than a cache.
///
/// Most of the largest non-cache locations used to report "no safe cleanup
/// command", which is true and useless. Model weights, SDKs, editors, browser
/// bundles and virtual machines all have a supported way to remove them, and
/// using it is safer than deleting the directory: an uninstaller knows about
/// registry entries, PATH changes and dependent components that a folder delete
/// leaves behind.
///
/// So the rule across the tool is: uninstall where the thing has an uninstaller,
/// delete only where it does not. Caches have no uninstaller and are the only
/// things offered for deletion.
///
/// Kept as a separate table rather than a field on every location, so adding a
/// route never means editing the location list.
/// </summary>
public static class UninstallRoutes
{
    private static readonly Dictionary<string, string> Routes = new(StringComparer.OrdinalIgnoreCase)
    {
        // ---- Model weights: per-item, never wholesale ------------------------
        ["ollama-models"] = "ollama list, then: ollama rm <model>",
        ["lmstudio-models"] = "LM Studio > My Models > remove the ones you no longer use",
        ["lmstudio-models-home"] = "LM Studio > My Models > remove the ones you no longer use",
        ["huggingface-hub"] = "hf cache ls, then hf cache rm model/<name>; hf cache prune removes old versions and unfinished downloads",
        ["comfyui-models"] = "ComfyUI > models: remove checkpoints you no longer use",
        ["automatic1111-models"] = "Stable Diffusion WebUI > models: remove unused checkpoints",
        ["jan-data"] = "Jan > Settings > Model Providers: delete the models you no longer use",
        ["msty-models"] = "Msty > Local AI > Manage models: delete the ones you no longer use",
        ["anythingllm-storage"] = "AnythingLLM > Settings: remove unused models, and delete workspaces you no longer use",
        ["pinokio-home"] = "Pinokio > home: open an app's menu and delete the apps you no longer use",
        ["gpt4all-models"] = "GPT4All > Models: remove the ones you no longer use",
        ["torch-cache"] = "Remove individual entries; torch re-downloads on demand",
        ["gguf-cache"] = "Remove individual .gguf files you no longer load",

        // ---- Editors and IDEs -------------------------------------------------
        ["vscode-extensions"] = "code --list-extensions, then: code --uninstall-extension <id>",
        ["cursor-extensions"] = "Cursor > Extensions: uninstall the ones you no longer use",
        ["claude-desktop-data"] = "Claude > Settings > This computer > System > Storage frees space here; never delete this folder by hand",
        ["claude-desktop-vm"] = "Used by the Claude app for its local sandbox; it goes when the Claude app is uninstalled",
        ["claude-code-history"] = "Your Claude Code conversations. Claude Code removes old ones by itself (cleanupPeriodDays, 30 days by default)",
        ["codex-sessions"] = "Your Codex conversations. Remove old sessions you no longer need from inside Codex",
        ["telegram-cache"] = "Telegram > Settings > Advanced > Manage local storage: clear it, or set a size limit",
        ["codex-archived-sessions"] = "Your archived Codex conversations. Delete old ones you no longer need from inside Codex",
        ["codex-worktrees"] = "In each project: git worktree list, then git worktree remove for the ones whose work is merged",
        ["fvm-versions"] = "fvm list, then fvm remove VERSION for the ones no project uses",
        ["fvm-versions-home"] = "fvm list, then fvm remove VERSION for the ones no project uses",
        ["antigravity-extensions"] = "Antigravity > Extensions: uninstall the ones you no longer use",
        ["antigravity-browser-model"] = "Close Antigravity first. The browser its agent uses downloads the model again when its AI features need it",
        ["antigravity-conversations"] = "Your Antigravity conversations. Remove old ones you no longer need from inside Antigravity",
        ["jetbrains-cache"] = "JetBrains Toolbox > Installed > uninstall older IDE versions",
        ["visualstudio-cache"] = "Visual Studio Installer > Modify, or Uninstall",
        ["unity-editors"] = "Unity Hub > Installs > remove older editor versions",
        ["android-sdk"] = "Android Studio > SDK Manager > uncheck platforms you do not build for",
        ["android-avd"] = "Android Studio > Device Manager > delete unused virtual devices",
        ["flutter-sdk"] = "Remove the SDK folder after taking it off PATH",
        ["godot-cache"] = "Remove older Godot versions from wherever you unpacked them",

        // ---- Toolchains and versions -----------------------------------------
        ["nvm-versions"] = "nvm list, then: nvm uninstall <version>",
        ["pyenv-versions"] = "pyenv versions, then: pyenv uninstall <version>",
        ["eclipse-p2-pool"] = "Remove Eclipse installs you no longer use with the Eclipse Installer; the shared pool shrinks with them",
        ["fnm-versions"] = "fnm list, then: fnm uninstall <version>",
        ["rustup-toolchains"] = "rustup toolchain list, then: rustup toolchain uninstall <name>",
        ["pipx-venvs"] = "pipx list, then: pipx uninstall <package>",
        ["ruby-gems"] = "gem list, then: gem uninstall <name>",
        ["dotnet-tools"] = "dotnet tool list --global, then: dotnet tool uninstall -g <id>",

        // ---- Browser bundles fetched by test runners -------------------------
        ["playwright-browsers"] = "npx playwright uninstall --all",
        ["puppeteer-browsers"] =
            "npx puppeteer browsers list, then: npx puppeteer browsers uninstall <build>",

        // ---- Virtual machines and containers ---------------------------------
        ["vagrant-boxes"] = "vagrant box list, then: vagrant box remove <name>",
        ["virtualbox-vms"] = "VirtualBox > right-click a machine > Remove > Delete all files",
        ["minikube"] = "minikube delete --all",
        ["podman-machine"] = "podman machine list, then: podman machine rm <name>",
        ["hyperv-vms"] = "Hyper-V Manager > right-click a machine > Checkpoints: delete old ones (they merge back into the disk); Delete removes the machine",
        ["docker-wsl"] =
            "docker system prune -a (add --volumes only if no container data needs keeping), then compact the disk",

        ["docker-desktop"] =
            "docker system prune -a (add --volumes only if no container data needs keeping)",
        ["podman-storage"] =
            "podman system prune -a (add --volumes only if no container data needs keeping)",

        // ---- macOS and Linux ------------------------------------------------
        ["ios-simulators"] =
            "xcrun simctl delete unavailable, then remove unused simulators in Xcode > Window > Devices and Simulators",
        ["xcode-archives"] =
            "Xcode > Window > Organizer > Archives: delete archives of builds you no longer support",
        ["flatpak-user"] =
            "flatpak uninstall --unused, then: flatpak uninstall <app> for apps you no longer use",

        // ---- The user's own files --------------------------------------------
        ["trash"] = "Empty the Trash from Finder or your file manager",
        ["downloads"] = "Open the folder and remove what you no longer need. This is not a cache.",
        ["windows-recall"] = "Settings > Privacy & security > Recall & snapshots: delete snapshots, or lower the storage limit",
        ["outlook-mail"] = "Outlook > File > Account Settings > Account Settings > your account > Change > Mail to keep offline: choose a shorter time; Outlook shrinks the file",
        ["spotify-cache"] = "Spotify > Settings > Storage > Clear cache (downloaded songs are listed there too)",
        ["spotify-store-cache"] = "Spotify > Settings > Storage > Clear cache (downloaded songs are listed there too)",
        ["iphone-backups"] = "Apple Devices app > General > Manage Backups: delete backups of devices you no longer use",
        ["iphone-backups-mac"] = "Finder > your iPhone or iPad > General > Manage Backups: delete backups of devices you no longer use",
        ["iphone-backups-itunes"] = "iTunes > Edit > Preferences > Devices: delete backups of devices you no longer use",
        ["recycle-bin"] = "Right-click the Recycle Bin and choose Empty Recycle Bin, once you are sure you will not want those files back",
        ["firefox-cache"] = "Firefox > Settings > Privacy and Security > Clear Data"
    };

    /// <summary>Null when the thing has no uninstaller, which is the case for caches.</summary>
    public static string? For(string locationId) =>
        Routes.TryGetValue(locationId, out var route) ? route
        : locationId.StartsWith(AndroidStudioCacheProvider.IdPrefix, StringComparison.Ordinal) ? "Android Studio > File > Invalidate Caches for the current version; delete an older version's folder in File Explorer once you no longer run it"
        : ImageAiInstallProvider.ToolName(locationId) is { } tool ? $"{tool} > models folder: remove the checkpoints and LoRAs you no longer use"
        : locationId.StartsWith(ChromiumAppCacheProvider.SiteDataPrefix, StringComparison.Ordinal)
            ? "In that browser profile: Settings > Privacy > Site data (chrome://settings/content/all or edge://settings/content/allSites): remove the largest sites you no longer use"
            : null;

    public static bool Has(string locationId) => Routes.ContainsKey(locationId);

    /// <summary>Every routed id, so a route pointing at a location that no
    /// longer exists can be caught rather than silently never shown.</summary>
    public static IReadOnlyCollection<string> Ids => Routes.Keys;

    public static int Count => Routes.Count;
}
