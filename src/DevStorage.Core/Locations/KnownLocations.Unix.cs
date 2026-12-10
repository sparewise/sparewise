using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// The macOS and Linux tables. Same rules as the Windows table, and the same id
/// wherever it is the same tool, so history, uninstall routes and the delete
/// rules carry over unchanged.
///
/// Where each tool keeps its data:
///   * Linux follows XDG: caches in ~/.cache, data in ~/.local/share.
///   * macOS convention is ~/Library/Caches, but several cross-platform tools
///     ignore it and use ~/.cache there too (Hugging Face, uv, PyTorch,
///     Puppeteer). Each row below uses what the tool itself does.
///
/// A path that is wrong here costs a "not installed", never a wrong number,
/// because every template names the tool's own directory. Tools whose default
/// could not be pinned down with confidence are left out rather than guessed.
/// Paths outside the home folder are left out too: they belong to the system or
/// another user, and scanning them would need permissions this tool never asks
/// for (/usr/share/ollama, /var/lib/docker, /Applications).
/// </summary>
public static partial class KnownLocations
{
    public static IReadOnlyList<ArtifactLocation> MacOS { get; } = new ArtifactLocation[]
    {
        // ---- Package managers / language toolchains -------------------------
        new("npm-cache", "npm cache", ArtifactCategory.PackageCache,
            @"%HOME%\.npm",
            CleanupCommand: "npm cache clean --force",
            RegeneratesAutomatically: true),

        new("pnpm-store", "pnpm store", ArtifactCategory.PackageCache,
            @"%HOME%\Library\pnpm\store",
            CleanupCommand: "pnpm store prune",
            RegeneratesAutomatically: true),

        new("yarn-cache", "Yarn cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\Yarn",
            CleanupCommand: "yarn cache clean",
            RegeneratesAutomatically: true),

        new("pip-cache", "pip cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\pip",
            CleanupCommand: "pip cache purge",
            RegeneratesAutomatically: true),

        new("nuget-packages", "NuGet packages", ArtifactCategory.PackageCache,
            @"%HOME%\.nuget\packages",
            CleanupCommand: "dotnet nuget locals global-packages --clear",
            RegeneratesAutomatically: true),

        new("gradle-cache", "Gradle cache", ArtifactCategory.PackageCache,
            @"%HOME%\.gradle\caches",
            RegeneratesAutomatically: true),

        new("maven-repo", "Maven repository", ArtifactCategory.PackageCache,
            @"%HOME%\.m2\repository",
            RegeneratesAutomatically: true),

        new("cargo-registry", "Cargo registry", ArtifactCategory.PackageCache,
            @"%HOME%\.cargo\registry",
            RegeneratesAutomatically: true),

        new("go-modcache", "Go module cache", ArtifactCategory.PackageCache,
            @"%HOME%\go\pkg\mod",
            CleanupCommand: "go clean -modcache",
            RegeneratesAutomatically: true),

        new("uv-cache", "uv cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\uv",
            CleanupCommand: "uv cache clean",
            RegeneratesAutomatically: true),

        new("bun-cache", "Bun cache", ArtifactCategory.PackageCache,
            @"%HOME%\.bun\install\cache",
            RegeneratesAutomatically: true),

        new("deno-cache", "Deno cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\deno",
            RegeneratesAutomatically: true),

        new("composer-cache", "Composer cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\composer",
            CleanupCommand: "composer clear-cache",
            RegeneratesAutomatically: true),

        new("pub-cache", "Dart/Flutter pub cache", ArtifactCategory.PackageCache,
            @"%HOME%\.pub-cache",
            RegeneratesAutomatically: true),

        new("rustup-toolchains", "Rust toolchains", ArtifactCategory.PackageCache,
            @"%HOME%\.rustup\toolchains",
            CleanupCommand: "rustup toolchain list",
            RegeneratesAutomatically: false),

        new("conda-pkgs", "Conda packages", ArtifactCategory.PackageCache,
            @"%HOME%\.conda\pkgs",
            CleanupCommand: "conda clean --all",
            RegeneratesAutomatically: true),

        new("poetry-cache", "Poetry cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\pypoetry",
            CleanupCommand: "poetry cache clear --all PyPI",
            RegeneratesAutomatically: true),

        new("nvm-versions", "nvm Node versions", ArtifactCategory.PackageCache,
            @"%HOME%\.nvm\versions",
            CleanupCommand: "nvm ls",
            RegeneratesAutomatically: false),

        new("fnm-versions", "fnm Node versions", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Application Support\fnm\node-versions",
            CleanupCommand: "fnm list",
            RegeneratesAutomatically: false),

        new("ruby-gems", "Ruby gems", ArtifactCategory.PackageCache,
            @"%HOME%\.gem",
            CleanupCommand: "gem list",
            RegeneratesAutomatically: false),

        new("nuget-http-cache", "NuGet HTTP cache", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\NuGet\http-cache",
            CleanupCommand: "dotnet nuget locals http-cache --clear",
            RegeneratesAutomatically: true),

        new("dotnet-tools", "dotnet global tools", ArtifactCategory.PackageCache,
            @"%HOME%\.dotnet\tools",
            CleanupCommand: "dotnet tool list --global",
            RegeneratesAutomatically: false),

        new("homebrew-cache", "Homebrew downloads", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\Homebrew",
            CleanupCommand: "brew cleanup --prune=all",
            RegeneratesAutomatically: true),

        new("cocoapods-cache", "CocoaPods cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\CocoaPods",
            CleanupCommand: "pod cache clean --all",
            RegeneratesAutomatically: true),

        new("swiftpm-cache", "Swift Package Manager cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\org.swift.swiftpm",
            RegeneratesAutomatically: true),

        new("sccache", "sccache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\Mozilla.sccache",
            RegeneratesAutomatically: true),

        new("terraform-plugins", "Terraform plugin cache", ArtifactCategory.PackageCache,
            @"%HOME%\.terraform.d\plugin-cache",
            RegeneratesAutomatically: true),

        // ---- Xcode: routinely the largest thing on a Mac developer's disk -----
        new("xcode-derived-data", "Xcode DerivedData", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Developer\Xcode\DerivedData",
            RegeneratesAutomatically: true),

        // Copied again from the device the next time it is connected.
        new("xcode-device-support", "Xcode device support", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Developer\Xcode\iOS DeviceSupport",
            RegeneratesAutomatically: true),

        // Needed to symbolicate crash reports from shipped builds. Not a cache.
        new("xcode-archives", "Xcode archives", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Developer\Xcode\Archives",
            RegeneratesAutomatically: false),

        // Each simulator is a whole device with its apps and data.
        new("ios-simulators", "iOS simulators", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Developer\CoreSimulator\Devices",
            CleanupCommand: "xcrun simctl delete unavailable",
            RegeneratesAutomatically: false),

        new("simulator-caches", "Simulator caches", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Developer\CoreSimulator\Caches",
            RegeneratesAutomatically: true),

        // ---- Local AI / LLM artifacts ---------------------------------------
        new("ollama-models", "Ollama models", ArtifactCategory.AiModels,
            @"%HOME%\.ollama\models",
            CleanupCommand: "ollama list",
            RegeneratesAutomatically: false),

        new("huggingface-hub", "Hugging Face cache", ArtifactCategory.AiModels,
            @"%HOME%\.cache\huggingface\hub",
            CleanupCommand: "hf cache ls",
            RegeneratesAutomatically: false),

        new("lmstudio-models", "LM Studio models", ArtifactCategory.AiModels,
            @"%HOME%\.lmstudio\models",
            RegeneratesAutomatically: false),

        new("torch-cache", "PyTorch hub cache", ArtifactCategory.AiModels,
            @"%HOME%\.cache\torch",
            RegeneratesAutomatically: false),

        new("comfyui-models", "ComfyUI models", ArtifactCategory.AiModels,
            @"%HOME%\ComfyUI\models",
            RegeneratesAutomatically: false),

        new("automatic1111-models", "Stable Diffusion models", ArtifactCategory.AiModels,
            @"%HOME%\stable-diffusion-webui\models",
            RegeneratesAutomatically: false),

        new("gguf-cache", "llama.cpp models", ArtifactCategory.AiModels,
            @"%HOME%\Library\Caches\llama.cpp",
            RegeneratesAutomatically: false),

        // ---- Containers / VMs -----------------------------------------------
        // Docker Desktop keeps every image, container and volume in one disk
        // image in here.
        new("docker-desktop", "Docker Desktop data", ArtifactCategory.Containers,
            @"%HOME%\Library\Containers\com.docker.docker\Data",
            CleanupCommand: "docker system prune -a",
            RegeneratesAutomatically: false),

        new("podman-machine", "Podman machines", ArtifactCategory.Containers,
            @"%HOME%\.local\share\containers\podman\machine",
            CleanupCommand: "podman machine list",
            RegeneratesAutomatically: false),

        new("vagrant-boxes", "Vagrant boxes", ArtifactCategory.Containers,
            @"%HOME%\.vagrant.d\boxes",
            CleanupCommand: "vagrant box list",
            RegeneratesAutomatically: false),

        new("virtualbox-vms", "VirtualBox machines", ArtifactCategory.Containers,
            @"%HOME%\VirtualBox VMs",
            RegeneratesAutomatically: false),

        new("minikube", "minikube", ArtifactCategory.Containers,
            @"%HOME%\.minikube",
            CleanupCommand: "minikube profile list",
            RegeneratesAutomatically: false),

        // ---- IDE / build caches ----------------------------------------------
        new("jetbrains-cache", "JetBrains caches", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Caches\JetBrains",
            RegeneratesAutomatically: false),

        new("vscode-extensions", "VS Code extensions", ArtifactCategory.IdeCache,
            @"%HOME%\.vscode\extensions",
            RegeneratesAutomatically: false),

        new("android-sdk", "Android SDK", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Android\sdk",
            RegeneratesAutomatically: false),

        new("android-avd", "Android emulators", ArtifactCategory.IdeCache,
            @"%HOME%\.android\avd",
            RegeneratesAutomatically: false),

        new("playwright-browsers", "Playwright browsers", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Caches\ms-playwright",
            CleanupCommand: "npx playwright uninstall --all",
            RegeneratesAutomatically: false),

        new("puppeteer-browsers", "Puppeteer browsers", ArtifactCategory.IdeCache,
            @"%HOME%\.cache\puppeteer",
            RegeneratesAutomatically: false),

        new("cypress-cache", "Cypress binaries", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Caches\Cypress",
            CleanupCommand: "npx cypress cache prune",
            RegeneratesAutomatically: true),

        new("electron-cache", "Electron build cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\electron",
            RegeneratesAutomatically: true),

        new("electron-builder-cache", "electron-builder cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\electron-builder",
            RegeneratesAutomatically: true),

        new("unreal-ddc", "Unreal derived data", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Application Support\Epic\UnrealEngine\Common\DerivedDataCache",
            RegeneratesAutomatically: true),

        new("godot-cache", "Godot cache", ArtifactCategory.IdeCache,
            @"%HOME%\Library\Application Support\Godot",
            RegeneratesAutomatically: false),

        // ---- Not developer-specific, but on every machine including theirs ---
        new("downloads", "Downloads", ArtifactCategory.PackageCache,
            @"%HOME%\Downloads",
            RegeneratesAutomatically: false),

        new("trash", "Trash", ArtifactCategory.PackageCache,
            @"%HOME%\.Trash",
            RegeneratesAutomatically: false),

        new("chrome-cache", "Chrome cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\Google\Chrome",
            RegeneratesAutomatically: true),

        // iPhone and iPad backups made through Finder. Personal data, never
        // deletable here; Finder deletes a backup properly. Reading this folder
        // needs Full Disk Access, and without it the row says it could not be read.
        new("iphone-backups-mac", "iPhone and iPad backups", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Application Support\MobileSync\Backup",
            RegeneratesAutomatically: false,
            DocsUrl: "https://support.apple.com/en-us/108809"),

        new("edge-cache", "Edge cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\Microsoft Edge",
            RegeneratesAutomatically: true),

        // Kept unoffered, as on Windows: a running browser owns these files.
        new("firefox-cache", "Firefox cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Caches\Firefox\Profiles",
            RegeneratesAutomatically: false),

        new("slack-cache", "Slack cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Application Support\Slack\Cache",
            RegeneratesAutomatically: true),

        new("discord-cache", "Discord cache", ArtifactCategory.PackageCache,
            @"%HOME%\Library\Application Support\discord\Cache",
            RegeneratesAutomatically: true),
    };

    public static IReadOnlyList<ArtifactLocation> Linux { get; } = new ArtifactLocation[]
    {
        // ---- Package managers / language toolchains -------------------------
        new("npm-cache", "npm cache", ArtifactCategory.PackageCache,
            @"%HOME%\.npm",
            CleanupCommand: "npm cache clean --force",
            RegeneratesAutomatically: true),

        new("pnpm-store", "pnpm store", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\pnpm\store",
            CleanupCommand: "pnpm store prune",
            RegeneratesAutomatically: true),

        new("yarn-cache", "Yarn cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\yarn",
            CleanupCommand: "yarn cache clean",
            RegeneratesAutomatically: true),

        new("pip-cache", "pip cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\pip",
            CleanupCommand: "pip cache purge",
            RegeneratesAutomatically: true),

        new("nuget-packages", "NuGet packages", ArtifactCategory.PackageCache,
            @"%HOME%\.nuget\packages",
            CleanupCommand: "dotnet nuget locals global-packages --clear",
            RegeneratesAutomatically: true),

        new("gradle-cache", "Gradle cache", ArtifactCategory.PackageCache,
            @"%HOME%\.gradle\caches",
            RegeneratesAutomatically: true),

        new("maven-repo", "Maven repository", ArtifactCategory.PackageCache,
            @"%HOME%\.m2\repository",
            RegeneratesAutomatically: true),

        new("cargo-registry", "Cargo registry", ArtifactCategory.PackageCache,
            @"%HOME%\.cargo\registry",
            RegeneratesAutomatically: true),

        new("go-modcache", "Go module cache", ArtifactCategory.PackageCache,
            @"%HOME%\go\pkg\mod",
            CleanupCommand: "go clean -modcache",
            RegeneratesAutomatically: true),

        new("uv-cache", "uv cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\uv",
            CleanupCommand: "uv cache clean",
            RegeneratesAutomatically: true),

        new("bun-cache", "Bun cache", ArtifactCategory.PackageCache,
            @"%HOME%\.bun\install\cache",
            RegeneratesAutomatically: true),

        new("deno-cache", "Deno cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\deno",
            RegeneratesAutomatically: true),

        new("composer-cache", "Composer cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\composer",
            CleanupCommand: "composer clear-cache",
            RegeneratesAutomatically: true),

        new("pub-cache", "Dart/Flutter pub cache", ArtifactCategory.PackageCache,
            @"%HOME%\.pub-cache",
            RegeneratesAutomatically: true),

        new("rustup-toolchains", "Rust toolchains", ArtifactCategory.PackageCache,
            @"%HOME%\.rustup\toolchains",
            CleanupCommand: "rustup toolchain list",
            RegeneratesAutomatically: false),

        new("conda-pkgs", "Conda packages", ArtifactCategory.PackageCache,
            @"%HOME%\.conda\pkgs",
            CleanupCommand: "conda clean --all",
            RegeneratesAutomatically: true),

        new("pipx-venvs", "pipx environments", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\pipx",
            CleanupCommand: "pipx list",
            RegeneratesAutomatically: false),

        new("poetry-cache", "Poetry cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\pypoetry",
            CleanupCommand: "poetry cache clear --all PyPI",
            RegeneratesAutomatically: true),

        new("nvm-versions", "nvm Node versions", ArtifactCategory.PackageCache,
            @"%HOME%\.nvm\versions",
            CleanupCommand: "nvm ls",
            RegeneratesAutomatically: false),

        new("fnm-versions", "fnm Node versions", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\fnm\node-versions",
            CleanupCommand: "fnm list",
            RegeneratesAutomatically: false),

        new("ruby-gems", "Ruby gems", ArtifactCategory.PackageCache,
            @"%HOME%\.gem",
            CleanupCommand: "gem list",
            RegeneratesAutomatically: false),

        new("nuget-http-cache", "NuGet HTTP cache", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\NuGet\http-cache",
            CleanupCommand: "dotnet nuget locals http-cache --clear",
            RegeneratesAutomatically: true),

        new("dotnet-tools", "dotnet global tools", ArtifactCategory.PackageCache,
            @"%HOME%\.dotnet\tools",
            CleanupCommand: "dotnet tool list --global",
            RegeneratesAutomatically: false),

        new("homebrew-cache", "Homebrew downloads", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\Homebrew",
            CleanupCommand: "brew cleanup --prune=all",
            RegeneratesAutomatically: true),

        new("bazel-output", "Bazel output", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\bazel\_bazel_" + Environment.UserName,
            // bazel clean only works inside a workspace, so no global command.
            RegeneratesAutomatically: true),

        new("sccache", "sccache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\sccache",
            RegeneratesAutomatically: true),

        new("terraform-plugins", "Terraform plugin cache", ArtifactCategory.PackageCache,
            @"%HOME%\.terraform.d\plugin-cache",
            RegeneratesAutomatically: true),

        // ---- Local AI / LLM artifacts ---------------------------------------
        // The official Linux installer runs Ollama as a system service with its
        // models under /usr/share/ollama, which is another user's and is not
        // scanned. Running it as yourself keeps them here.
        new("ollama-models", "Ollama models", ArtifactCategory.AiModels,
            @"%HOME%\.ollama\models",
            CleanupCommand: "ollama list",
            RegeneratesAutomatically: false),

        new("huggingface-hub", "Hugging Face cache", ArtifactCategory.AiModels,
            @"%HOME%\.cache\huggingface\hub",
            CleanupCommand: "hf cache ls",
            RegeneratesAutomatically: false),

        new("lmstudio-models", "LM Studio models", ArtifactCategory.AiModels,
            @"%HOME%\.lmstudio\models",
            RegeneratesAutomatically: false),

        new("torch-cache", "PyTorch hub cache", ArtifactCategory.AiModels,
            @"%HOME%\.cache\torch",
            RegeneratesAutomatically: false),

        new("comfyui-models", "ComfyUI models", ArtifactCategory.AiModels,
            @"%HOME%\ComfyUI\models",
            RegeneratesAutomatically: false),

        new("automatic1111-models", "Stable Diffusion models", ArtifactCategory.AiModels,
            @"%HOME%\stable-diffusion-webui\models",
            RegeneratesAutomatically: false),

        new("gguf-cache", "llama.cpp models", ArtifactCategory.AiModels,
            @"%HOME%\.cache\llama.cpp",
            RegeneratesAutomatically: false),

        // ---- Containers / VMs -----------------------------------------------
        // Docker Desktop for Linux. The Docker Engine keeps its data in
        // /var/lib/docker, which belongs to root and is not scanned;
        // `docker system df` reports it instead.
        new("docker-desktop", "Docker Desktop data", ArtifactCategory.Containers,
            @"%HOME%\.docker\desktop\vms",
            CleanupCommand: "docker system prune -a",
            RegeneratesAutomatically: false),

        // Rootless Podman keeps every image and container here.
        new("podman-storage", "Podman images and containers", ArtifactCategory.Containers,
            @"%HOME%\.local\share\containers\storage",
            CleanupCommand: "podman system prune -a",
            RegeneratesAutomatically: false),

        new("podman-machine", "Podman machines", ArtifactCategory.Containers,
            @"%HOME%\.local\share\containers\podman\machine",
            CleanupCommand: "podman machine list",
            RegeneratesAutomatically: false),

        new("vagrant-boxes", "Vagrant boxes", ArtifactCategory.Containers,
            @"%HOME%\.vagrant.d\boxes",
            CleanupCommand: "vagrant box list",
            RegeneratesAutomatically: false),

        new("virtualbox-vms", "VirtualBox machines", ArtifactCategory.Containers,
            @"%HOME%\VirtualBox VMs",
            RegeneratesAutomatically: false),

        new("minikube", "minikube", ArtifactCategory.Containers,
            @"%HOME%\.minikube",
            CleanupCommand: "minikube profile list",
            RegeneratesAutomatically: false),

        // ---- Desktop app platforms -------------------------------------------
        // Installed apps and runtimes, not a cache. Unused runtimes left behind
        // by removed apps are the usual surprise.
        new("flatpak-user", "Flatpak apps and runtimes", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\flatpak",
            CleanupCommand: "flatpak uninstall --unused",
            RegeneratesAutomatically: false),

        // ---- IDE / build caches ----------------------------------------------
        new("jetbrains-cache", "JetBrains caches", ArtifactCategory.IdeCache,
            @"%HOME%\.cache\JetBrains",
            RegeneratesAutomatically: false),

        new("vscode-extensions", "VS Code extensions", ArtifactCategory.IdeCache,
            @"%HOME%\.vscode\extensions",
            RegeneratesAutomatically: false),

        new("android-sdk", "Android SDK", ArtifactCategory.IdeCache,
            @"%HOME%\Android\Sdk",
            RegeneratesAutomatically: false),

        new("android-avd", "Android emulators", ArtifactCategory.IdeCache,
            @"%HOME%\.android\avd",
            RegeneratesAutomatically: false),

        new("playwright-browsers", "Playwright browsers", ArtifactCategory.IdeCache,
            @"%HOME%\.cache\ms-playwright",
            CleanupCommand: "npx playwright uninstall --all",
            RegeneratesAutomatically: false),

        new("puppeteer-browsers", "Puppeteer browsers", ArtifactCategory.IdeCache,
            @"%HOME%\.cache\puppeteer",
            RegeneratesAutomatically: false),

        new("cypress-cache", "Cypress binaries", ArtifactCategory.IdeCache,
            @"%HOME%\.cache\Cypress",
            CleanupCommand: "npx cypress cache prune",
            RegeneratesAutomatically: true),

        new("electron-cache", "Electron build cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\electron",
            RegeneratesAutomatically: true),

        new("electron-builder-cache", "electron-builder cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\electron-builder",
            RegeneratesAutomatically: true),

        new("unreal-ddc", "Unreal derived data", ArtifactCategory.IdeCache,
            @"%HOME%\.config\Epic\UnrealEngine\Common\DerivedDataCache",
            RegeneratesAutomatically: true),

        new("godot-cache", "Godot cache", ArtifactCategory.IdeCache,
            @"%HOME%\.local\share\godot",
            RegeneratesAutomatically: false),

        // ---- Not developer-specific, but on every machine including theirs ---
        new("downloads", "Downloads", ArtifactCategory.PackageCache,
            @"%HOME%\Downloads",
            RegeneratesAutomatically: false),

        new("trash", "Trash", ArtifactCategory.PackageCache,
            @"%HOME%\.local\share\Trash",
            CleanupCommand: "gio trash --empty",
            RegeneratesAutomatically: false),

        new("thumbnail-cache", "Thumbnail cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\thumbnails",
            RegeneratesAutomatically: true),

        new("chrome-cache", "Chrome cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\google-chrome",
            RegeneratesAutomatically: true),

        // Shaders the graphics driver compiled for games; compiled again on the
        // next launch. Mesa's default place (Intel and AMD) and NVIDIA's.
        new("mesa-shader-cache", "Mesa shader cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\mesa_shader_cache",
            RegeneratesAutomatically: true,
            DocsUrl: "https://docs.mesa3d.org/envvars.html"),

        new("nvidia-glcache", "NVIDIA shader cache", ArtifactCategory.PackageCache,
            @"%HOME%\.nv\GLCache",
            RegeneratesAutomatically: true),

        new("edge-cache", "Edge cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\microsoft-edge",
            RegeneratesAutomatically: true),

        new("firefox-cache", "Firefox cache", ArtifactCategory.PackageCache,
            @"%HOME%\.cache\mozilla\firefox",
            RegeneratesAutomatically: false),

        new("slack-cache", "Slack cache", ArtifactCategory.PackageCache,
            @"%HOME%\.config\Slack\Cache",
            RegeneratesAutomatically: true),

        new("discord-cache", "Discord cache", ArtifactCategory.PackageCache,
            @"%HOME%\.config\discord\Cache",
            RegeneratesAutomatically: true),
    };

    /// <summary>
    /// Every table, named, so rules can be checked on all of them from any OS.
    /// Computed rather than initialised: static initialisers in the parts of a
    /// partial class run in an unspecified order.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<ArtifactLocation>> Tables =>
        new Dictionary<string, IReadOnlyList<ArtifactLocation>>
        {
            ["Windows"] = Windows,
            ["macOS"] = MacOS,
            ["Linux"] = Linux
        };
}
