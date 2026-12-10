using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// The known developer and AI artifact locations. Pure data — add rows freely.
///
/// Cleanup commands follow the rules in MILESTONE-1.md §7.1:
///   * prefer the tool's own native cleanup command
///   * a raw rmdir only where the directory provably regenerates
///   * where no safe command exists, offer none
/// </summary>
public static partial class KnownLocations
{
    /// <summary>The table for the system this is running on.</summary>
    public static IReadOnlyList<ArtifactLocation> All =>
        OperatingSystem.IsWindows() ? Windows :
        OperatingSystem.IsMacOS() ? MacOS :
        Linux;

    public static IReadOnlyList<ArtifactLocation> Windows { get; } = new ArtifactLocation[]
    {
        // ---- Package managers / language toolchains -------------------------
        new("npm-cache", "npm cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\npm-cache",
            CleanupCommand: "npm cache clean --force",
            RegeneratesAutomatically: true),

        new("pnpm-store", "pnpm store", ArtifactCategory.PackageCache,
            @"%LocalAppData%\pnpm\store",
            CleanupCommand: "pnpm store prune",
            RegeneratesAutomatically: true),

        new("yarn-cache", "Yarn cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Yarn\Cache",
            CleanupCommand: "yarn cache clean",
            RegeneratesAutomatically: true),

        new("pip-cache", "pip cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\pip\Cache",
            CleanupCommand: "pip cache purge",
            RegeneratesAutomatically: true),

        new("nuget-packages", "NuGet packages", ArtifactCategory.PackageCache,
            @"%UserProfile%\.nuget\packages",
            CleanupCommand: "dotnet nuget locals global-packages --clear",
            RegeneratesAutomatically: true),

        new("gradle-cache", "Gradle cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\.gradle\caches",
            CleanupCommand: null, // no native prune; rmdir is offered via RegeneratesAutomatically
            RegeneratesAutomatically: true),

        new("maven-repo", "Maven repository", ArtifactCategory.PackageCache,
            @"%UserProfile%\.m2\repository",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("cargo-registry", "Cargo registry", ArtifactCategory.PackageCache,
            @"%UserProfile%\.cargo\registry",
            CleanupCommand: null, // `cargo cache -a` needs the cargo-cache plugin installed
            RegeneratesAutomatically: true),

        new("go-modcache", "Go module cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\go\pkg\mod",
            CleanupCommand: "go clean -modcache",
            RegeneratesAutomatically: true),

        new("go-build-cache", "Go build cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\go-build",
            CleanupCommand: "go clean -cache",
            RegeneratesAutomatically: true),

        new("vcpkg-archives", "vcpkg binary cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\vcpkg\archives",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("conan-cache", "Conan packages", ArtifactCategory.PackageCache,
            @"%UserProfile%\.conan2\p",
            CleanupCommand: "conan remove \"*\" -c",
            RegeneratesAutomatically: true),

        // ---- Local AI / LLM artifacts ---------------------------------------
        new("jan-data", "Jan models and chats", ArtifactCategory.AiModels,
            @"%AppData%\Jan\data",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("msty-models", "Msty models", ArtifactCategory.AiModels,
            @"%AppData%\Msty\models",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("anythingllm-storage", "AnythingLLM models and documents", ArtifactCategory.AiModels,
            @"%AppData%\anythingllm-desktop\storage",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Pinokio installs whole AI apps (each with its own Python and models) under one folder.
        new("pinokio-home", "Pinokio AI apps", ArtifactCategory.AiModels,
            @"%UserProfile%\pinokio",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("gpt4all-models", "GPT4All models", ArtifactCategory.AiModels,
            @"%LocalAppData%\nomic.ai\GPT4All",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Deliberately no blanket delete commands: model weights are expensive to
        // re-download and are not caches.
        new("ollama-models", "Ollama models", ArtifactCategory.AiModels,
            @"%UserProfile%\.ollama\models",
            CleanupCommand: "ollama list",  // user picks a model, then `ollama rm <model>`
            RegeneratesAutomatically: false),

        new("huggingface-hub", "Hugging Face cache", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\huggingface\hub",
            CleanupCommand: "hf cache ls",  // then `hf cache rm model/<name>`; `hf cache prune` drops old versions
            RegeneratesAutomatically: false),

        // hf_xet's upload helpers (shard cache, resumable-upload staging). Hugging Face's guide says the whole
        // folder can be removed; downloaded models are never kept here.
        new("huggingface-xet", "Hugging Face Xet cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\.cache\huggingface\xet",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // The datasets library's own cache: downloads rebuild, but processed data may exist only here. Shown only.
        new("huggingface-datasets", "Hugging Face datasets cache", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\huggingface\datasets",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("lmstudio-models", "LM Studio models", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\lm-studio\models",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // LM Studio 0.3 and later keep models here instead.
        new("lmstudio-models-home", "LM Studio models", ArtifactCategory.AiModels,
            @"%UserProfile%\.lmstudio\models",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // OpenAI Whisper (speech to text) and ChromaDB's default embedding model: downloaded on first
        // use and again whenever missing, so they can come back but are left to the person.
        new("whisper-models", "Whisper speech models", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\whisper",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("chroma-models", "Chroma embedding models", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\chroma",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("torch-cache", "PyTorch hub cache", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\torch",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // ---- Containers / VMs -----------------------------------------------
        new("docker-wsl", "Docker Desktop data", ArtifactCategory.Containers,
            @"%LocalAppData%\Docker\wsl",
            // No --volumes: anonymous volumes can hold database data.
            CleanupCommand: "docker system prune -a",
            RegeneratesAutomatically: false),

        // ---- IDE / build caches ----------------------------------------------
        new("jetbrains-cache", "JetBrains caches", ArtifactCategory.IdeCache,
            @"%LocalAppData%\JetBrains",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("vscode-extensions", "VS Code extensions", ArtifactCategory.IdeCache,
            @"%UserProfile%\.vscode\extensions",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // VS Code's own rebuildable folders (an Electron app, like Cursor): extension
        // packages it downloaded, and its caches. Cleared with VS Code closed, they
        // come back as needed; installed extensions and settings are elsewhere.
        new("vscode-extension-downloads", "VS Code extension downloads", ArtifactCategory.IdeCache,
            @"%AppData%\Code\CachedExtensionVSIXs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("vscode-cache", "VS Code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Code\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("vscode-cached-data", "VS Code code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Code\CachedData",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("vscode-code-cache", "VS Code script cache", ArtifactCategory.IdeCache,
            @"%AppData%\Code\Code Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // GitHub Copilot Chat in VS Code: search indexes it builds, but also its agents'
        // saved work, so it is shown and never offered for deletion.
        new("copilot-chat-storage", "GitHub Copilot Chat data", ArtifactCategory.AiModels,
            @"%AppData%\Code\User\globalStorage\github.copilot-chat",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("visualstudio-cache", "Visual Studio cache", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Microsoft\VisualStudio",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("android-sdk", "Android SDK", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Android\Sdk",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("android-avd", "Android emulators", ArtifactCategory.IdeCache,
            @"%UserProfile%\.android\avd",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("uv-cache", "uv cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\uv\cache",
            CleanupCommand: "uv cache clean",
            RegeneratesAutomatically: true),

        new("bun-cache", "Bun cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\.bun\install\cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("deno-cache", "Deno cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\deno",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("composer-cache", "Composer cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Composer",
            CleanupCommand: "composer clear-cache",
            RegeneratesAutomatically: true),

        new("pub-cache", "Dart/Flutter pub cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Pub\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("rustup-toolchains", "Rust toolchains", ArtifactCategory.PackageCache,
            @"%UserProfile%\.rustup\toolchains",
            // Removing a toolchain is a targeted decision, not a cache purge.
            CleanupCommand: "rustup toolchain list",
            RegeneratesAutomatically: false),

        new("playwright-browsers", "Playwright browsers", ArtifactCategory.IdeCache,
            @"%LocalAppData%\ms-playwright",
            CleanupCommand: "npx playwright uninstall --all",
            RegeneratesAutomatically: false),

        // The Go port of Playwright keeps its own driver and browsers; a project downloads them again when it runs.
        new("playwright-go-browsers", "Playwright for Go browsers", ArtifactCategory.IdeCache,
            @"%LocalAppData%\ms-playwright-go",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Jedi, the Python code-completion engine behind many editors, rebuilds this from the installed packages.
        new("jedi-cache", "Python code completion cache (Jedi)", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Jedi",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("puppeteer-browsers", "Puppeteer browsers", ArtifactCategory.IdeCache,
            @"%UserProfile%\.cache\puppeteer",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("electron-cache", "Electron build cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\electron",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Node headers node-gyp downloads per Node version to build native modules;
        // fetched again on the next native build.
        new("node-gyp-cache", "node-gyp headers", ArtifactCategory.PackageCache,
            @"%LocalAppData%\node-gyp\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("conda-pkgs", "Conda packages", ArtifactCategory.PackageCache,
            @"%UserProfile%\.conda\pkgs",
            CleanupCommand: "conda clean --all",
            RegeneratesAutomatically: true),

        new("pipx-venvs", "pipx environments", ArtifactCategory.PackageCache,
            @"%UserProfile%\.local\pipx",
            // Removing these uninstalls working tools, so no blanket command.
            CleanupCommand: "pipx list",
            RegeneratesAutomatically: false),

        new("poetry-cache", "Poetry cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\pypoetry\Cache",
            CleanupCommand: "poetry cache clear --all PyPI",
            RegeneratesAutomatically: true),

        new("comfyui-models", "ComfyUI models", ArtifactCategory.AiModels,
            @"%UserProfile%\ComfyUI\models",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("automatic1111-models", "Stable Diffusion models", ArtifactCategory.AiModels,
            @"%UserProfile%\stable-diffusion-webui\models",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("gguf-cache", "llama.cpp models", ArtifactCategory.AiModels,
            @"%UserProfile%\.cache\llama.cpp",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // ---- Browser and test-runner binaries --------------------------------
        // Each of these silently downloads a full browser, which is why they are
        // so often a surprise.
        new("cypress-cache", "Cypress binaries", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Cypress\Cache",
            CleanupCommand: "npx cypress cache prune",
            RegeneratesAutomatically: true),

        new("electron-builder-cache", "electron-builder cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\electron-builder\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // ---- Version and package managers ------------------------------------
        new("nvm-versions", "nvm Node versions", ArtifactCategory.PackageCache,
            @"%AppData%\nvm",
            // Removing a version uninstalls a toolchain, so list rather than purge.
            CleanupCommand: "nvm list",
            RegeneratesAutomatically: false),

        new("fnm-versions", "fnm Node versions", ArtifactCategory.PackageCache,
            @"%AppData%\fnm\node-versions",
            CleanupCommand: "fnm list",
            RegeneratesAutomatically: false),

        new("scoop-cache", "Scoop download cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\scoop\cache",
            CleanupCommand: "scoop cache rm *",
            RegeneratesAutomatically: true),

        // winget's own logs; it keeps about a week of them and writes new ones on every run.
        new("winget-logs", "winget logs", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState\DiagOutputDir",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("chocolatey-cache", "Chocolatey cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Temp\chocolatey",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("ruby-gems", "Ruby gems", ArtifactCategory.PackageCache,
            @"%UserProfile%\.gem",
            // `gem cleanup` removes old versions of installed gems, which is a
            // decision rather than a cache purge.
            CleanupCommand: "gem list",
            RegeneratesAutomatically: false),

        new("nuget-http-cache", "NuGet HTTP cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\NuGet\v3-cache",
            CleanupCommand: "dotnet nuget locals http-cache --clear",
            RegeneratesAutomatically: true),

        new("dotnet-tools", "dotnet global tools", ArtifactCategory.PackageCache,
            @"%UserProfile%\.dotnet\tools",
            // These are installed tools, not a cache.
            CleanupCommand: "dotnet tool list --global",
            RegeneratesAutomatically: false),

        // ---- Build systems ----------------------------------------------------
        new("bazel-output", "Bazel output", ArtifactCategory.PackageCache,
            @"%UserProfile%\_bazel_" + Environment.UserName,
            // bazel clean only works inside a workspace, so no global command.
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("sccache", "sccache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Mozilla\sccache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("terraform-plugins", "Terraform plugin cache", ArtifactCategory.PackageCache,
            @"%AppData%\terraform.d\plugin-cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Scala and JVM build tools: downloads only; settings live elsewhere (~/.sbt itself is not offered).
        new("coursier-cache", "Coursier cache (Scala)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Coursier\cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("ivy-cache", "Ivy cache (sbt, Ant)", ArtifactCategory.PackageCache,
            @"%UserProfile%\.ivy2\cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("sbt-boot", "sbt launcher downloads", ArtifactCategory.PackageCache,
            @"%UserProfile%\.sbt\boot",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Julia keeps precompiled packages per version; the packages themselves stay.
        new("julia-compiled", "Julia precompiled packages", ArtifactCategory.PackageCache,
            @"%UserProfile%\.julia\compiled",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("zig-cache", "Zig global cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\zig",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // ---- Virtual machines -------------------------------------------------
        // Virtual disks hold entire operating systems. None of these are caches
        // and none of them get a delete command.
        new("vagrant-boxes", "Vagrant boxes", ArtifactCategory.Containers,
            @"%UserProfile%\.vagrant.d\boxes",
            CleanupCommand: "vagrant box list",
            RegeneratesAutomatically: false),

        new("virtualbox-vms", "VirtualBox machines", ArtifactCategory.Containers,
            @"%UserProfile%\VirtualBox VMs",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("minikube", "minikube", ArtifactCategory.Containers,
            @"%UserProfile%\.minikube",
            CleanupCommand: "minikube profile list",
            RegeneratesAutomatically: false),

        new("podman-machine", "Podman machines", ArtifactCategory.Containers,
            @"%LocalAppData%\containers\podman",
            CleanupCommand: "podman machine list",
            RegeneratesAutomatically: false),

        // Hyper-V's default place for virtual machines and their disks; checkpoints (.avhdx) pile up beside the
        // disks and only merge back when deleted in Hyper-V Manager.
        new("hyperv-vms", "Hyper-V virtual machines", ArtifactCategory.Containers,
            @"%Public%\Documents\Hyper-V",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // ---- Game engines -----------------------------------------------------
        // Engine installs and derived data are routinely the largest thing on a
        // game developer's disk.
        new("unity-editors", "Unity editors", ArtifactCategory.IdeCache,
            @"%ProgramFiles%\Unity\Hub\Editor",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("unity-asset-cache", "Unity asset cache", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Unity\cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("unreal-ddc", "Unreal derived data", ArtifactCategory.IdeCache,
            @"%LocalAppData%\UnrealEngine\Common\DerivedDataCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("godot-cache", "Godot cache", ArtifactCategory.IdeCache,
            @"%AppData%\Godot",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // ---- SDKs -------------------------------------------------------------
        new("flutter-sdk", "Flutter SDK", ArtifactCategory.IdeCache,
            @"%LocalAppData%\flutter",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // ---- Not developer-specific, but on every machine including theirs ---

        // Downloads is the user's own files. It is frequently the largest thing
        // on a machine and worth reporting, but it regenerates from nothing and
        // is never offered for deletion. Installers and datasets someone saved
        // are not a cache.
        new("downloads", "Downloads", ArtifactCategory.PackageCache,
            @"%UserProfile%\Downloads",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Already-deleted files. Emptying is the user's decision, through the
        // native command, not something a checkbox should do for them.
        new("recycle-bin", "Recycle Bin", ArtifactCategory.PackageCache,
            @"%SystemDrive%\$Recycle.Bin",
            CleanupCommand: "Clear-RecycleBin -Force",
            RegeneratesAutomatically: false),

        // Deliberately not a blanket delete. Running applications hold files in
        // here, and Windows' own cleanup only removes those past an age
        // threshold. An age-limited command is given instead, so the default
        // rmdir fallback is never offered for this one.
        // Installers built with Squirrel (Discord, Teams classic, Slack, GitHub Desktop and others)
        // unpack here and often leave it behind. Recreated only while an install runs.
        new("squirrel-temp", "Leftover installer files", ArtifactCategory.PackageCache,
            @"%LocalAppData%\SquirrelTemp",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Roblox and Roblox Studio keep the installers they downloaded; the launcher downloads again
        // when it next updates. Versions (the installed game itself) is not this folder.
        new("roblox-downloads", "Roblox downloaded installers", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Roblox\Downloads",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Classic Outlook's offline copy of the mailbox (.ost) lives here by default and often reaches
        // 10-50 GB on work PCs. Outlook shrinks it when it keeps less mail offline. Older Outlook versions
        // also kept .pst archives here, which exist only on this PC, so the folder is shown, never offered.
        new("outlook-mail", "Outlook mail on this PC", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Microsoft\Outlook",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("windows-temp", "Temporary files", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Temp",
            CleanupCommand:
                "Get-ChildItem $env:TEMP -Recurse -File | " +
                "Where-Object LastWriteTime -lt (Get-Date).AddDays(-7) | " +
                "Remove-Item -Force -ErrorAction SilentlyContinue",
            RegeneratesAutomatically: true),

        new("crash-dumps", "Crash dumps", ArtifactCategory.PackageCache,
            @"%LocalAppData%\CrashDumps",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("windows-error-reporting", "Error reports", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Microsoft\Windows\WER",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // ---- AI coding tools ---------------------------------------------------
        // Cursor, Windsurf and the Claude desktop app are Electron apps: their
        // Cache, Code Cache and CachedData folders rebuild by themselves (clear
        // them with the app closed; a file in use simply stays). Conversation
        // history, extensions and the Claude app's VM bundles are the person's
        // data or the app's own, so they are shown but never offered for deletion.
        new("cursor-cache", "Cursor cache", ArtifactCategory.IdeCache,
            @"%AppData%\Cursor\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("cursor-cached-data", "Cursor code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Cursor\CachedData",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("cursor-extensions", "Cursor extensions", ArtifactCategory.IdeCache,
            @"%UserProfile%\.cursor\extensions",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("cursor-extension-downloads", "Cursor extension downloads", ArtifactCategory.IdeCache,
            @"%AppData%\Cursor\CachedExtensionVSIXs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Cursor's chats and settings database (state.vscdb) plus a backup copy of the same size;
        // it grows with chat history, to several GB each. The person's own data: shown, never offered.
        new("cursor-chat-state", "Cursor chat history and settings", ArtifactCategory.AiModels,
            @"%AppData%\Cursor\User\globalStorage",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("windsurf-cached-data", "Windsurf code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Windsurf\CachedData",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("windsurf-cache", "Windsurf cache", ArtifactCategory.IdeCache,
            @"%AppData%\Windsurf\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Kiro and Trae are VS Code-based AI editors with the same rebuildable folders as Cursor.
        new("kiro-cache", "Kiro cache", ArtifactCategory.IdeCache,
            @"%AppData%\Kiro\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("kiro-cached-data", "Kiro code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Kiro\CachedData",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("trae-cache", "Trae cache", ArtifactCategory.IdeCache,
            @"%AppData%\Trae\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("trae-cached-data", "Trae code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Trae\CachedData",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Language servers the Zed editor downloads; it fetches them again when a file needs one.
        new("zed-languages", "Zed language servers", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Zed\languages",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("claude-desktop-cache", "Claude app cache", ArtifactCategory.IdeCache,
            @"%AppData%\Claude\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("claude-desktop-code-cache", "Claude app code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Claude\Code Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Newer Claude versions keep settings, sign-in and Cowork tasks here, with a README asking that nothing in it be
        // deleted: shown with its size, freed only through Claude's own Storage setting.
        new("claude-desktop-data", "Claude app data", ArtifactCategory.AiModels,
            @"%LocalAppData%\Claude-Data",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("claude-desktop-vm", "Claude app VM bundles", ArtifactCategory.AiModels,
            @"%AppData%\Claude\vm_bundles",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("claude-code-history", "Claude Code conversation history", ArtifactCategory.AiModels,
            @"%UserProfile%\.claude\projects",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // The Codex app's own runtime (tools it downloads to run). Downloadable again, but whether the
        // app does that by itself is not documented, so it is shown, not offered.
        new("codex-runtimes", "Codex app runtime", ArtifactCategory.PackageCache,
            @"%UserProfile%\.cache\codex-runtimes",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // A backup Antigravity made of its own data, including its memory of conversations ("brain").
        new("antigravity-backup", "Antigravity backup", ArtifactCategory.AiModels,
            @"%UserProfile%\.gemini\antigravity-backup",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("codex-sessions", "Codex conversation history", ArtifactCategory.AiModels,
            @"%UserProfile%\.codex\sessions",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Telegram Desktop's downloaded photos, videos and files from chats; they stay on Telegram's servers.
        // Removed only in Telegram's own storage screen, which can also cap its size.
        new("telegram-cache", "Telegram downloaded media", ArtifactCategory.IdeCache,
            @"%AppData%\Telegram Desktop\tdata\user_data",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Conversations Codex moved out of the main list; still the person's own history.
        new("codex-archived-sessions", "Codex archived conversations", ArtifactCategory.AiModels,
            @"%UserProfile%\.codex\archived_sessions",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Copies of repositories Codex checks out to work in parallel; each may hold unmerged work.
        new("codex-worktrees", "Codex worktrees", ArtifactCategory.IdeCache,
            @"%UserProfile%\.codex\worktrees",
            CleanupCommand: "git worktree list",
            RegeneratesAutomatically: false),

        // Flutter SDK versions installed with FVM (FVM 3 on Windows, then the older home folder).
        new("fvm-versions", "Flutter versions (FVM)", ArtifactCategory.IdeCache,
            @"%LocalAppData%\fvm\versions",
            CleanupCommand: "fvm list",
            RegeneratesAutomatically: false),

        new("fvm-versions-home", "Flutter versions (FVM, older)", ArtifactCategory.IdeCache,
            @"%UserProfile%\fvm\versions",
            CleanupCommand: "fvm list",
            RegeneratesAutomatically: false),

        // Codex desktop app (Microsoft Store package; its publisher id is fixed).
        new("codex-desktop-cache", "Codex app cache", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Roaming\Codex\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("codex-desktop-logs", "Codex app logs", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Local\Codex\Logs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Google Antigravity (an editor built like VS Code) and the browser its agent drives.
        new("antigravity-cache", "Antigravity cache", ArtifactCategory.IdeCache,
            @"%AppData%\Antigravity\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("antigravity-cached-data", "Antigravity code cache", ArtifactCategory.IdeCache,
            @"%AppData%\Antigravity\CachedData",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("antigravity-extension-downloads", "Antigravity extension downloads", ArtifactCategory.IdeCache,
            @"%AppData%\Antigravity\CachedExtensionVSIXs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("antigravity-crash-reports", "Antigravity crash reports", ArtifactCategory.IdeCache,
            @"%AppData%\Antigravity\Crashpad",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("antigravity-extensions", "Antigravity extensions", ArtifactCategory.IdeCache,
            @"%UserProfile%\.antigravity\extensions",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("antigravity-browser-cache", "Antigravity browser cache", ArtifactCategory.IdeCache,
            @"%UserProfile%\.gemini\antigravity-browser-profile\Default\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("antigravity-browser-code-cache", "Antigravity browser code cache", ArtifactCategory.IdeCache,
            @"%UserProfile%\.gemini\antigravity-browser-profile\Default\Code Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("antigravity-browser-model", "Antigravity browser's on-device AI model", ArtifactCategory.AiModels,
            @"%UserProfile%\.gemini\antigravity-browser-profile\OptGuideOnDeviceModel",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("antigravity-conversations", "Antigravity agent conversations", ArtifactCategory.IdeCache,
            @"%UserProfile%\.gemini\antigravity",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // More AI coding agents. Their task and chat histories are the person's work and are only
        // shown; the code index and downloaded packages are rebuilt by the tool itself.
        new("gemini-cli-sessions", "Gemini CLI sessions and checkpoints", ArtifactCategory.IdeCache,
            @"%UserProfile%\.gemini\tmp",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("cline-tasks", "Cline tasks and checkpoints (VS Code)", ArtifactCategory.IdeCache,
            @"%AppData%\Code\User\globalStorage\saoudrizwan.claude-dev",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("roo-code-tasks", "Roo Code tasks and checkpoints (VS Code)", ArtifactCategory.IdeCache,
            @"%AppData%\Code\User\globalStorage\rooveterinaryinc.roo-cline",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("continue-index", "Continue code index", ArtifactCategory.IdeCache,
            @"%UserProfile%\.continue\index",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("opencode-cache", "OpenCode downloaded packages", ArtifactCategory.IdeCache,
            @"%UserProfile%\.cache\opencode",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("opencode-data", "OpenCode sessions", ArtifactCategory.IdeCache,
            @"%UserProfile%\.local\share\opencode",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // ---- Browser caches --------------------------------------------------
        // Pure cache, and large on a machine used for web work.
        new("chrome-cache", "Chrome cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Google\Chrome\User Data\Default\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("edge-cache", "Edge cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Microsoft\Edge\User Data\Default\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),
        // Firefox, Thunderbird and other Mozilla-engine apps: each profile's cache2 is found by
        // GeckoAppCacheProvider. Their bookmarks, logins and mail are in the roaming profile, never listed.

        // Dropbox keeps copies of files it recently changed or deleted here, and empties it itself every few days;
        // its own help says it can be cleared. Only the default Dropbox folder is looked at.
        new("dropbox-cache", "Dropbox cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\Dropbox\.dropbox.cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // ---- Chat and meeting apps, which cache aggressively -----------------
        new("slack-cache", "Slack cache", ArtifactCategory.PackageCache,
            @"%AppData%\Slack\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("discord-cache", "Discord cache", ArtifactCategory.PackageCache,
            @"%AppData%\discord\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Zoom's own logs and problem reports; it starts new ones. Its data folder holds the
        // person's backgrounds and avatars, so it is never listed.
        // Spotify (desktop app): streamed music it keeps, plus songs downloaded for offline listening,
        // in one folder. Spotify documents this place and its own Settings > Storage > Clear cache.
        // Shown with that route, not cleared here, because offline downloads are the person's choice.
        // Not yet measured on this test PC (Spotify not installed); a missing folder shows nothing.
        new("spotify-cache", "Spotify music cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Spotify\Storage",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Spotify from the Microsoft Store keeps the same music cache inside its package; shown the same way.
        new("spotify-store-cache", "Spotify music cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\LocalCache\Spotify\Data",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("zoom-logs", "Zoom logs", ArtifactCategory.PackageCache,
            @"%AppData%\Zoom\logs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("zoom-reports", "Zoom problem reports", ArtifactCategory.PackageCache,
            @"%AppData%\Zoom\reports",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Classic Teams (retired in 2025) often stays behind with its web caches. Only the three folders Microsoft's
        // own "clear the Teams cache" steps name; its settings (desktop-config.json, storage.json) stay.
        new("teams-classic-cache", "Teams (classic) cache", ArtifactCategory.PackageCache,
            @"%AppData%\Microsoft\Teams\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("teams-classic-code-cache", "Teams (classic) cache", ArtifactCategory.PackageCache,
            @"%AppData%\Microsoft\Teams\Code Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("teams-classic-gpucache", "Teams (classic) cache", ArtifactCategory.PackageCache,
            @"%AppData%\Microsoft\Teams\GPUCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("teams-cache", "Teams cache", ArtifactCategory.PackageCache,
            // Only Teams' built-in browser data, the bulk of the cache. The settings file (theme,
            // language) and uploaded call backgrounds sit beside it in MSTeams and exist only here.
            @"%LocalAppData%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Content creators. Only apps whose cache location is fixed and whose
        // vendor says it rebuilds by itself. Projects, footage and exports are
        // elsewhere and never listed. DaVinci Resolve keeps its cache wherever
        // the user's first media storage is, so it is not guessed at.
        new("adobe-media-cache", "Adobe media cache (Premiere Pro)", ArtifactCategory.PackageCache,
            @"%AppData%\Adobe\Common\Media Cache Files",
            CleanupCommand: null,
            RegeneratesAutomatically: true,
            DocsUrl: "https://helpx.adobe.com/premiere/desktop/troubleshooting/media-issues/delete-media-cache-files-manually.html"),

        new("adobe-media-cache-db", "Adobe media cache database", ArtifactCategory.PackageCache,
            @"%AppData%\Adobe\Common\Media Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true,
            DocsUrl: "https://helpx.adobe.com/premiere/desktop/troubleshooting/media-issues/delete-media-cache-files-manually.html"),

        new("capcut-cache", "CapCut cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\CapCut\User Data\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Games and graphics: shaders the graphics driver compiled for games it
        // has run. The driver compiles them again; the cost is a slower first
        // launch with some stutter. Windows' own Disk Cleanup offers the DirectX
        // one. NVIDIA has moved its cache between driver versions, so each
        // documented place is listed and only the ones present are shown.
        new("directx-shader-cache", "DirectX shader cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\D3DSCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("nvidia-dxcache", "NVIDIA shader cache (DirectX)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\NVIDIA\DXCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true,
            DocsUrl: "https://nvidia.custhelp.com/app/answers/detail/a_id/5735"),

        new("nvidia-glcache", "NVIDIA shader cache (OpenGL and Vulkan)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\NVIDIA\GLCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true,
            DocsUrl: "https://nvidia.custhelp.com/app/answers/detail/a_id/5735"),

        new("nvidia-dxcache-perdriver", "NVIDIA shader cache (newer drivers)", ArtifactCategory.PackageCache,
            @"%UserProfile%\AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true,
            DocsUrl: "https://nvidia.custhelp.com/app/answers/detail/a_id/5735"),

        // AMD Radeon: the same kind of shader caches, one folder per graphics API. Only these four:
        // AMD\CN beside them holds the Adrenalin settings and stays.
        new("amd-dxcache", "AMD shader cache (DirectX)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\AMD\DxCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("amd-dxccache", "AMD shader cache (DirectX 12)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\AMD\DxcCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("amd-vkcache", "AMD shader cache (Vulkan)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\AMD\VkCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("amd-glcache", "AMD shader cache (OpenGL)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\AMD\GLCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // iPhone and iPad system updates iTunes downloaded (.ipsw, 5-8 GB each). iTunes downloads one
        // again only when a device needs it. Backups live elsewhere (iphone-backups-itunes) and are not this.
        new("itunes-ipsw", "iPhone and iPad update files (iTunes)", ArtifactCategory.PackageCache,
            @"%AppData%\Apple Computer\iTunes\iPhone Software Updates",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // iTunes keeps iPad updates in a folder of their own beside the iPhone one.
        new("itunes-ipsw-ipad", "iPhone and iPad update files (iTunes)", ArtifactCategory.PackageCache,
            @"%AppData%\Apple Computer\iTunes\iPad Software Updates",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // iTunes from the Microsoft Store keeps the same folders inside its package.
        new("itunes-store-ipsw", "iPhone and iPad update files (iTunes)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Packages\AppleInc.iTunes_nzyj5cx40ttqa\LocalCache\Roaming\Apple Computer\iTunes\iPhone Software Updates",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("itunes-store-ipsw-ipad", "iPhone and iPad update files (iTunes)", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Packages\AppleInc.iTunes_nzyj5cx40ttqa\LocalCache\Roaming\Apple Computer\iTunes\iPad Software Updates",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Games: Steam prepares shaders per game and per graphics driver and prepares them again when
        // missing. Only the default Steam folder; libraries on other drives are not guessed at.
        new("steam-shadercache", "Steam shader cache", ArtifactCategory.PackageCache,
            @"%ProgramFiles(x86)%\Steam\steamapps\shadercache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Intel graphics: the same kind of shader cache. Only this folder; the rest of LocalLow\Intel stays.
        new("intel-shadercache", "Intel shader cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\AppData\LocalLow\Intel\ShaderCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Epic Games Launcher: its store pages, which Epic's own help says to delete when the launcher
        // misbehaves. Newer launchers add a version number to the folder name. Saved\Config (settings)
        // and Saved\Data (what is installed) beside them stay.
        new("epic-webcache", "Epic Games Launcher web cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\EpicGamesLauncher\Saved\webcache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("epic-webcache-4147", "Epic Games Launcher web cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\EpicGamesLauncher\Saved\webcache_4147",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("epic-webcache-4430", "Epic Games Launcher web cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\EpicGamesLauncher\Saved\webcache_4430",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Today's launcher (seen on a test PC, October 2026) keeps its pages in the Epic Online Services browser
        // instead, three folders down; only its two caches, not the cookies and settings beside them.
        new("epic-eos-cache", "Epic Games Launcher web cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Epic Games\EOSOverlay\BrowserCache\0\Default\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("epic-eos-code-cache", "Epic Games Launcher web cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Epic Games\EOSOverlay\BrowserCache\0\Default\Code Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("epic-logs", "Epic Games Launcher logs", ArtifactCategory.PackageCache,
            @"%LocalAppData%\EpicGamesLauncher\Saved\Logs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Adobe Acrobat: font lists and page thumbnails it builds again. Security, JavaScripts and
        // Preferences in Roaming, and GenTechData (AI assistant history) beside these, stay.
        new("acrobat-cache", "Adobe Acrobat cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Adobe\Acrobat\DC\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("acrobat-thumbcache", "Adobe Acrobat cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Adobe\Acrobat\DC\ThumbCache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // LINE: stickers and the pictures and files opened from chats. Shown, never offered: LINE keeps chat
        // photos and files on its servers only for a while, so for an old chat this copy may be the last one.
        new("line-cache", "LINE cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\LINE\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        // Minecraft: only the launcher's web pages and the logs. saves, resourcepacks, screenshots and
        // the settings files beside them are the player's and stay.
        new("minecraft-webcache", "Minecraft Launcher web cache", ArtifactCategory.PackageCache,
            @"%AppData%\.minecraft\webcache2",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("minecraft-logs", "Minecraft logs", ArtifactCategory.PackageCache,
            @"%AppData%\.minecraft\logs",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // More developer downloads that come back on the next build.
        new("gradle-wrapper-dists", "Gradle wrapper downloads", ArtifactCategory.PackageCache,
            @"%UserProfile%\.gradle\wrapper\dists",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("yarn-berry-cache", "Yarn (Berry) cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\Yarn\Berry\cache",
            CleanupCommand: "yarn cache clean --mirror",
            RegeneratesAutomatically: true),

        new("gradle-daemon", "Gradle daemon logs", ArtifactCategory.PackageCache,
            @"%UserProfile%\.gradle\daemon",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("gopls-cache", "Go language server cache", ArtifactCategory.IdeCache,
            @"%LocalAppData%\gopls",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("pipenv-cache", "Pipenv cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\pipenv\pipenv\Cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        new("hugo-cache", "Hugo cache", ArtifactCategory.PackageCache,
            @"%LocalAppData%\hugo_cache",
            CleanupCommand: "hugo mod clean --all",
            RegeneratesAutomatically: true),

        new("kubectl-cache", "kubectl cache", ArtifactCategory.PackageCache,
            @"%UserProfile%\.kube\cache",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Python versions installed with pyenv-win: working tools, so routed, never offered.
        new("pyenv-versions", "pyenv Python versions", ArtifactCategory.PackageCache,
            @"%UserProfile%\.pyenv\pyenv-win\versions",
            CleanupCommand: "pyenv versions",
            RegeneratesAutomatically: false),

        // Eclipse's shared plugin pool: every installed Eclipse uses it, so routed, never offered.
        new("eclipse-p2-pool", "Eclipse shared plugins", ArtifactCategory.IdeCache,
            @"%UserProfile%\.p2\pool",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("typescript-cache", "TypeScript typings cache", ArtifactCategory.IdeCache,
            @"%LocalAppData%\Microsoft\TypeScript",
            CleanupCommand: null,
            RegeneratesAutomatically: true),

        // Households: iPhone and iPad backups. Often the largest single thing on
        // a family PC, and personal data, so never deletable here: Apple's app
        // deletes a backup properly, one at a time. Apple documents both places.
        // Windows Recall (Copilot+ PCs): its snapshots of the screen and their index. The person's
        // own history, so shown and never offered; Windows' own page deletes snapshots or caps their
        // size. Folder as found by published security research on Recall (2024); not yet measured
        // here on a Copilot+ PC. Missing folder means nothing is shown.
        new("windows-recall", "Windows Recall snapshots", ArtifactCategory.AiModels,
            @"%LocalAppData%\CoreAIPlatform.00\UKP",
            CleanupCommand: null,
            RegeneratesAutomatically: false),

        new("iphone-backups", "iPhone and iPad backups (Apple Devices)", ArtifactCategory.PackageCache,
            @"%UserProfile%\Apple\MobileSync\Backup",
            CleanupCommand: null,
            RegeneratesAutomatically: false,
            DocsUrl: "https://support.apple.com/en-us/108809"),

        new("iphone-backups-itunes", "iPhone and iPad backups (iTunes)", ArtifactCategory.PackageCache,
            @"%AppData%\Apple Computer\MobileSync\Backup",
            CleanupCommand: null,
            RegeneratesAutomatically: false,
            DocsUrl: "https://support.apple.com/en-us/108809"),

    };

    public static ArtifactLocation? ById(string id) =>
        All.FirstOrDefault(l => l.Id == id);
}
