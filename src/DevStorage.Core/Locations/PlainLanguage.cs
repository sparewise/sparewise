namespace DevStorage.Core.Locations;

/// <summary>
/// One plain sentence per location: what it is, and what removing it costs.
/// Written for someone who has never heard of the tool that made it.
///
/// Only a location that rebuilds by itself may be called "Rebuilds itself", and
/// every one that does is; a test holds this against the tables, so the words
/// can never promise more than the delete rules allow.
/// </summary>
public static class PlainLanguage
{
    public const string SafePrefix = "Rebuilds itself: ";

    private static readonly Dictionary<string, string> Explanations = new(StringComparer.OrdinalIgnoreCase)
    {
        // ---- Downloaded packages that come back on their own -------------
        ["vscode-extension-downloads"] = SafePrefix + "extension packages VS Code downloaded. Close VS Code first; it downloads them again if needed.",
        ["vscode-cache"] = SafePrefix + "temporary files of VS Code. Close VS Code first; it makes them again.",
        ["vscode-cached-data"] = SafePrefix + "code VS Code prepared to start faster. Close VS Code first; it makes it again.",
        ["vscode-code-cache"] = SafePrefix + "scripts VS Code prepared to run faster. Close VS Code first; it makes them again.",
        ["copilot-chat-storage"] = "What GitHub Copilot Chat keeps in VS Code: search indexes and its agents' saved work. Manage it inside VS Code.",
        ["cursor-cache"] = SafePrefix + "temporary files of the Cursor editor. Close Cursor first; it makes them again.",
        ["cursor-cached-data"] = SafePrefix + "code Cursor prepared to start faster. Close Cursor first; it makes it again.",
        ["cursor-extension-downloads"] = SafePrefix + "extension packages Cursor downloaded. Installed extensions stay; it downloads again what it needs.",
        ["cursor-chat-state"] = "Your Cursor chats and settings, plus a backup of the same size. It grows with every chat; delete old chats inside Cursor.",
        ["squirrel-temp"] = SafePrefix + "files app installers unpacked and left behind. They make new ones only while installing.",
        ["cursor-extensions"] = "Add-ons installed in Cursor. Remove the ones you no longer use inside Cursor.",
        ["windsurf-cached-data"] = SafePrefix + "code Windsurf prepared to start faster. Close Windsurf first; it makes it again.",
        ["windsurf-cache"] = SafePrefix + "temporary files of the Windsurf editor. Close Windsurf first; it makes them again.",
        ["kiro-cache"] = SafePrefix + "temporary files of the Kiro editor. Close Kiro first; it makes them again.",
        ["kiro-cached-data"] = SafePrefix + "code Kiro prepared to start faster. Close Kiro first; it makes it again.",
        ["trae-cache"] = SafePrefix + "temporary files of the Trae editor. Close Trae first; it makes them again.",
        ["trae-cached-data"] = SafePrefix + "code Trae prepared to start faster. Close Trae first; it makes it again.",
        ["zed-languages"] = SafePrefix + "language servers the Zed editor downloaded. Close Zed first; it downloads them again when needed.",
        ["claude-desktop-cache"] = SafePrefix + "temporary files of the Claude app. Close Claude first; it makes them again.",
        ["claude-desktop-code-cache"] = SafePrefix + "code the Claude app prepared to start faster. Close Claude first; it makes it again.",
        ["claude-desktop-data"] = "Your Claude settings, sign-in and Cowork tasks. Free space from Claude: Settings > This computer > System > Storage.",
        ["claude-desktop-vm"] = "Files the Claude app uses to run its helper on your computer. They belong to the app.",
        ["claude-code-history"] = "Your Claude Code conversations. Claude Code removes old ones by itself.",
        ["codex-runtimes"] = "Tools the Codex app downloaded to run. It belongs to the app; reinstalling Codex brings it back.",
        ["antigravity-backup"] = "A backup Antigravity made of its data, including what it remembers of your chats. Keep it unless you are sure.",
        ["codex-sessions"] = "Your Codex conversations. Keep the ones you may want to look back at.",
        ["telegram-cache"] = "Photos, videos and files Telegram downloaded from your chats. They stay in Telegram's cloud and download again when opened.",
        ["codex-archived-sessions"] = "Codex conversations you archived. Keep the ones you may want to look back at.",
        ["codex-worktrees"] = "Copies of your projects that Codex works in. One may hold changes not yet merged, so check before removing.",
        ["fvm-versions"] = "Flutter versions installed with FVM. Remove the ones no project uses; FVM can install them again.",
        ["fvm-versions-home"] = "Flutter versions installed with an older FVM. Remove the ones no project uses; FVM can install them again.",
        ["codex-desktop-cache"] = SafePrefix + "temporary files of the Codex app. Close Codex first; it makes them again.",
        ["codex-desktop-logs"] = SafePrefix + "logs the Codex app writes while it runs. Close Codex first; it writes new ones.",
        ["antigravity-cache"] = SafePrefix + "temporary files of the Antigravity editor. Close Antigravity first; it makes them again.",
        ["antigravity-cached-data"] = SafePrefix + "code Antigravity prepared to start faster. Close Antigravity first; it makes it again.",
        ["antigravity-extension-downloads"] = SafePrefix + "extension packages Antigravity downloaded. Close Antigravity first; it downloads them again if needed.",
        ["antigravity-crash-reports"] = SafePrefix + "reports Antigravity saved after it crashed. Nothing needs them to run.",
        ["antigravity-extensions"] = "Add-ons installed in Antigravity. Remove the ones you no longer use inside Antigravity.",
        ["antigravity-browser-cache"] = SafePrefix + "temporary files of the browser Antigravity's agent uses. Close Antigravity first; it makes them again.",
        ["antigravity-browser-code-cache"] = SafePrefix + "code the browser Antigravity's agent uses prepared to start faster. Close Antigravity first; it makes it again.",
        ["antigravity-browser-model"] = "An AI model the browser Antigravity's agent uses keeps on this PC. The browser downloads it again when its AI features need it.",
        ["antigravity-conversations"] = "Your Antigravity agent conversations and its memory. Keep the ones you may want to look back at.",
        ["gemini-cli-sessions"] = "Gemini CLI's saved sessions and the checkpoints it uses to undo its edits. Keep the ones you may want to go back to.",
        ["cline-tasks"] = "Your Cline tasks, chats and the checkpoints it uses to undo its edits. Remove old tasks from Cline's history inside VS Code.",
        ["roo-code-tasks"] = "Your Roo Code tasks, chats and the checkpoints it uses to undo its edits. Remove old tasks from Roo Code's history inside VS Code.",
        ["continue-index"] = SafePrefix + "the index Continue builds of your code to search it. Continue builds it again when it next opens a project.",
        ["opencode-cache"] = SafePrefix + "packages OpenCode downloaded for its models and tools. It downloads them again when needed.",
        ["opencode-data"] = "Your OpenCode sessions and their history. Keep the ones you may want to look back at.",
        ["npm-cache"] = SafePrefix + "copies of JavaScript packages. They download again when a project needs them.",
        ["pnpm-store"] = SafePrefix + "shared JavaScript packages. Projects fetch them again on their next install.",
        ["yarn-cache"] = SafePrefix + "copies of JavaScript packages. They download again when needed.",
        ["bun-cache"] = SafePrefix + "copies of JavaScript packages. They download again when needed.",
        ["deno-cache"] = SafePrefix + "downloaded code for Deno programs. It downloads again when needed.",
        ["pip-cache"] = SafePrefix + "copies of Python packages. They download again when needed.",
        ["uv-cache"] = SafePrefix + "copies of Python packages. They download again when needed.",
        ["poetry-cache"] = SafePrefix + "copies of Python packages. They download again when needed.",
        ["conda-pkgs"] = SafePrefix + "Python and data-science package downloads. They download again when needed.",
        ["nuget-packages"] = SafePrefix + "copies of .NET packages. They download again on the next build.",
        ["nuget-http-cache"] = SafePrefix + "temporary .NET download files. They are fetched again when needed.",
        ["gradle-cache"] = SafePrefix + "Java and Android build downloads. The next build fetches them again.",
        ["maven-repo"] = SafePrefix + "Java libraries. The next build downloads the ones it needs.",
        ["cargo-registry"] = SafePrefix + "Rust package downloads. They download again on the next build.",
        ["go-modcache"] = SafePrefix + "Go package downloads. They download again on the next build.",
        ["composer-cache"] = SafePrefix + "PHP package downloads. They download again when needed.",
        ["pub-cache"] = SafePrefix + "Dart and Flutter packages. They download again when a project needs them.",
        ["homebrew-cache"] = SafePrefix + "installers Homebrew already used. Your installed programs are not affected.",
        ["cocoapods-cache"] = SafePrefix + "iOS library downloads. They download again when a project needs them.",
        ["swiftpm-cache"] = SafePrefix + "Swift package downloads. They download again when a project needs them.",
        ["winget-logs"] = SafePrefix + "records winget writes each time it runs. It writes new ones as needed.",
        ["scoop-cache"] = SafePrefix + "installers Scoop already used. Your installed programs are not affected.",
        ["chocolatey-cache"] = SafePrefix + "installers Chocolatey already used. Your installed programs are not affected.",
        ["electron-cache"] = SafePrefix + "downloads used to build desktop apps. They download again when needed.",
        ["electron-builder-cache"] = SafePrefix + "downloads used to package desktop apps. They download again when needed.",
        ["gradle-daemon"] = SafePrefix + "log files from Gradle's background build process. Gradle writes new ones as it runs.",
        ["gopls-cache"] = SafePrefix + "the index Go's language server builds for your editor. It is rebuilt when you next open Go code.",
        ["pipenv-cache"] = SafePrefix + "Python packages Pipenv downloaded. They download again when needed.",
        ["hugo-cache"] = SafePrefix + "modules and images Hugo downloaded or resized for your sites. Hugo makes them again on the next build.",
        ["kubectl-cache"] = SafePrefix + "what kubectl learned about your clusters' APIs. It reads it again on the next command.",
        ["pyenv-versions"] = "Python versions installed with pyenv. Remove the ones no project uses with pyenv uninstall.",
        ["eclipse-p2-pool"] = "Plugins shared by every Eclipse you installed. Remove an Eclipse you no longer use from its installer; do not delete this folder by hand.",
        ["go-build-cache"] = SafePrefix + "compiled Go code kept to make builds faster. Go builds it again when needed.",
        ["vcpkg-archives"] = SafePrefix + "C++ libraries vcpkg already built, kept to save time. vcpkg builds them again when needed.",
        ["conan-cache"] = SafePrefix + "C++ packages Conan downloaded or built. Conan gets them again when a project needs them.",
        ["node-gyp-cache"] = SafePrefix + "Node.js headers used to build add-ons for Node. They download again when needed.",
        ["terraform-plugins"] = SafePrefix + "infrastructure plugin downloads. They download again when needed.",
        ["coursier-cache"] = SafePrefix + "Scala libraries Coursier downloaded. They download again when a project builds.",
        ["ivy-cache"] = SafePrefix + "Java and Scala libraries sbt or Ant downloaded. They download again when a project builds.",
        ["sbt-boot"] = SafePrefix + "the parts sbt downloads to start. It downloads them again the next time it runs.",
        ["julia-compiled"] = SafePrefix + "Julia packages prepared to load faster. Your packages stay; the first load after is slower.",
        ["zig-cache"] = SafePrefix + "compiled Zig code kept to make builds faster. Zig builds it again when needed.",

        // ---- Build output that is made again -----------------------------
        ["bazel-output"] = SafePrefix + "build output. The next build makes it again, more slowly.",
        ["sccache"] = SafePrefix + "saved compiler results. Builds are slower until it refills.",
        ["xcode-derived-data"] = SafePrefix + "Xcode build files. Xcode rebuilds them the next time you build.",
        ["xcode-device-support"] = SafePrefix + "iPhone and iPad debugging files. Xcode copies them again when a device is connected.",
        ["simulator-caches"] = SafePrefix + "iOS simulator caches. They are rebuilt when a simulator starts.",
        ["unity-asset-cache"] = SafePrefix + "Unity's processed assets. Unity rebuilds them when a project opens.",
        ["unreal-ddc"] = SafePrefix + "Unreal Engine's processed assets. They are rebuilt when a project opens.",
        ["cypress-cache"] = SafePrefix + "test-runner downloads. They download again when tests run.",

        // ---- App and system caches ----------------------------------------
        ["chrome-cache"] = SafePrefix + "saved web pages and images. Chrome downloads them again as you browse.",
        ["jedi-cache"] = SafePrefix + "notes an editor's Python code completion made. It makes them again from your installed packages.",
        ["edge-cache"] = SafePrefix + "saved web pages and images. Edge downloads them again as you browse.",
        ["slack-cache"] = SafePrefix + "Slack's saved images and files. Your messages are kept on Slack's servers.",
        ["dropbox-cache"] = SafePrefix + "copies of files Dropbox recently changed. Your Dropbox files are not touched.",
        ["adobe-media-cache"] = SafePrefix + "Premiere Pro's preview files. Projects and footage are not touched. Close Premiere first.",
        ["adobe-media-cache-db"] = SafePrefix + "Premiere Pro's index of its media cache. It is rebuilt; close Premiere first.",
        ["capcut-cache"] = SafePrefix + "CapCut's temporary preview files. Your CapCut projects are kept elsewhere and not touched.",
        ["mesa-shader-cache"] = SafePrefix + "graphics prepared for games and apps. They are prepared again; the next launch may be slower.",
        ["directx-shader-cache"] = SafePrefix + "graphics prepared for games and apps. Windows prepares them again; the next launch may be slower.",
        ["nvidia-dxcache"] = SafePrefix + "graphics your NVIDIA card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["nvidia-glcache"] = SafePrefix + "graphics your NVIDIA card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["nvidia-dxcache-perdriver"] = SafePrefix + "graphics your NVIDIA card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["amd-dxcache"] = SafePrefix + "graphics your AMD Radeon card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["amd-dxccache"] = SafePrefix + "graphics your AMD Radeon card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["amd-vkcache"] = SafePrefix + "graphics your AMD Radeon card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["amd-glcache"] = SafePrefix + "graphics your AMD Radeon card prepared for games. They are prepared again; games may stutter briefly at first.",
        ["itunes-ipsw"] = SafePrefix + "iPhone and iPad updates iTunes downloaded. It downloads one again when needed; backups are elsewhere.",
        ["itunes-ipsw-ipad"] = SafePrefix + "iPhone and iPad updates iTunes downloaded. It downloads one again when needed; backups are elsewhere.",
        ["itunes-store-ipsw"] = SafePrefix + "iPhone and iPad updates iTunes downloaded. It downloads one again when needed; backups are elsewhere.",
        ["itunes-store-ipsw-ipad"] = SafePrefix + "iPhone and iPad updates iTunes downloaded. It downloads one again when needed; backups are elsewhere.",
        ["intel-shadercache"] = SafePrefix + "graphics your Intel chip prepared for games. They are prepared again; games may stutter briefly at first.",
        ["epic-webcache"] = SafePrefix + "store pages the Epic Games Launcher saved. It loads them again; your games and settings stay.",
        ["epic-webcache-4147"] = SafePrefix + "store pages the Epic Games Launcher saved. It loads them again; your games and settings stay.",
        ["epic-webcache-4430"] = SafePrefix + "store pages the Epic Games Launcher saved. It loads them again; your games and settings stay.",
        ["epic-eos-cache"] = SafePrefix + "store pages the Epic Games Launcher saved. It loads them again; your games and settings stay.",
        ["epic-eos-code-cache"] = SafePrefix + "scripts the Epic Games Launcher prepared. It prepares them again; your games and settings stay.",
        ["epic-logs"] = SafePrefix + "old Epic Games Launcher logs. New ones are written as needed.",
        ["acrobat-cache"] = SafePrefix + "font lists Adobe Acrobat builds. It builds them again; your PDFs and settings stay.",
        ["acrobat-thumbcache"] = SafePrefix + "page thumbnails Adobe Acrobat saved. It makes them again; your PDFs and settings stay.",
        ["line-cache"] = "Stickers and chat pictures LINE saved. Old chat photos may exist only here, so manage them inside LINE.",
        ["minecraft-webcache"] = SafePrefix + "web pages the Minecraft Launcher saved. It loads them again; your worlds and settings stay.",
        ["minecraft-logs"] = SafePrefix + "old Minecraft logs. Your worlds, screenshots and settings stay.",
        ["steam-shadercache"] = SafePrefix + "graphics Steam prepared for your games. Steam prepares them again; games may stutter briefly at first.",
        ["gradle-wrapper-dists"] = SafePrefix + "Gradle versions your projects downloaded. Each project downloads its version again on the next build.",
        ["yarn-berry-cache"] = SafePrefix + "copies of packages Yarn downloaded. They download again when needed.",
        ["typescript-cache"] = SafePrefix + "type definitions VS Code downloaded for JavaScript help. They download again when needed.",
        ["spotify-cache"] = "Music Spotify keeps on this PC, including songs you downloaded. Clear it in Spotify: Settings, Storage.",
        ["spotify-store-cache"] = "Music Spotify keeps on this PC, including songs you downloaded. Clear it in Spotify: Settings, Storage.",
        ["zoom-logs"] = SafePrefix + "notes Zoom keeps about its own running. Zoom starts new ones; your meetings, chats and backgrounds are elsewhere.",
        ["zoom-reports"] = SafePrefix + "reports Zoom wrote after it had a problem. Zoom does not need them again.",
        ["discord-cache"] = SafePrefix + "Discord's saved images and files. Your messages are kept on Discord's servers.",
        ["teams-classic-cache"] = SafePrefix + "web data the old Teams kept. Old Teams was retired; the new Teams does not use it.",
        ["teams-classic-code-cache"] = SafePrefix + "scripts the old Teams prepared. Old Teams was retired; the new Teams does not use them.",
        ["teams-classic-gpucache"] = SafePrefix + "graphics the old Teams prepared. Old Teams was retired; the new Teams does not use them.",
        ["teams-cache"] = SafePrefix + "Teams' web data. Chats stay on Microsoft's servers; Teams may ask you to sign in again. Settings and backgrounds are kept.",
        ["thumbnail-cache"] = SafePrefix + "small preview pictures of your files. They are made again when you open a folder.",
        ["roblox-downloads"] = SafePrefix + "installers Roblox already used. Roblox stays installed and downloads again when it updates.",
        ["whisper-models"] = "Speech-to-text models Whisper downloaded. Remove ones you no longer use; Whisper downloads a model again when needed.",
        ["chroma-models"] = "The model ChromaDB uses to compare texts. It downloads it again the next time it needs it.",
        ["outlook-mail"] = "Outlook's copy of your mailbox for working offline. Keep less mail offline in Outlook to make it smaller.",
        ["windows-temp"] = SafePrefix + "temporary files older than a week. Only old ones are removed; open programs are not disturbed.",
        ["crash-dumps"] = SafePrefix + "records left by programs that crashed. Nothing uses them unless you report the crash.",
        ["windows-error-reporting"] = SafePrefix + "error reports Windows already collected. Nothing needs them afterwards.",

        // ---- Your call: models --------------------------------------------
        ["jan-data"] = "AI models you downloaded in Jan, and your Jan chats. Remove models you no longer use from Jan's Settings > Model Providers.",
        ["msty-models"] = "AI models you downloaded in Msty. Remove the ones you no longer use from Msty's model manager; each can be downloaded again.",
        ["anythingllm-storage"] = "AnythingLLM's models, your uploaded documents and their search index. Remove what you no longer use from inside AnythingLLM.",
        ["pinokio-home"] = "AI apps installed through Pinokio, each with its own Python and models. Delete the apps you no longer use from Pinokio's home screen.",
        ["gpt4all-models"] = "AI models you downloaded in GPT4All. Remove the ones you no longer use from GPT4All's Models page; each can be downloaded again.",
        ["ollama-models"] = "AI models you downloaded for Ollama. Remove the ones you no longer use; each can be downloaded again.",
        ["huggingface-xet"] = SafePrefix + "helper files Hugging Face keeps to make uploads faster. Your downloaded models are not here.",
        ["huggingface-datasets"] = "Datasets downloaded and prepared by Hugging Face. Downloads come back, but prepared data may exist only here.",
        ["huggingface-hub"] = "AI models and datasets from Hugging Face. Remove ones you no longer use; they can be downloaded again.",
        ["lmstudio-models"] = "AI models you downloaded in LM Studio. Remove the ones you no longer use.",
        ["lmstudio-models-home"] = "AI models you downloaded in LM Studio. Remove the ones you no longer use.",
        ["torch-cache"] = "AI models downloaded by PyTorch programs. They download again, slowly, if needed.",
        ["comfyui-models"] = "Image-generation models for ComfyUI. Remove the ones you no longer use.",
        ["automatic1111-models"] = "Image-generation models for Stable Diffusion. Remove the ones you no longer use.",
        ["gguf-cache"] = "AI models downloaded by llama.cpp. Remove the ones you no longer use.",

        // ---- Your call: virtual machines and containers --------------------
        ["docker-wsl"] = "Everything inside Docker: images, containers and their data. Clean it up from Docker, never by deleting the folder.",
        ["docker-desktop"] = "Everything inside Docker: images, containers and their data. Clean it up from Docker, never by deleting the folder.",
        ["podman-storage"] = "Everything inside Podman: images, containers and their data. Clean it up from Podman.",
        ["hyperv-vms"] = "Complete virtual computers Hyper-V runs, with their checkpoints. Remove old checkpoints or whole machines only in Hyper-V Manager.",
        ["podman-machine"] = "Podman's virtual machines. Remove the ones you no longer use from Podman.",
        ["vagrant-boxes"] = "Virtual machine images for Vagrant. Remove the ones you no longer use.",
        ["virtualbox-vms"] = "Complete virtual computers, with everything saved inside them. Remove only ones you no longer need.",
        ["minikube"] = "A local Kubernetes cluster and its data. Remove it from minikube if you no longer use it.",
        ["ios-simulators"] = "Simulated iPhones and iPads, with their apps and data. Remove ones for old iOS versions.",

        // ---- Your call: installed tools -----------------------------------
        ["android-sdk"] = "Tools for building Android apps. Remove Android versions you no longer build for.",
        ["android-avd"] = "Simulated Android phones, with their data. Remove the ones you no longer use.",
        ["jetbrains-cache"] = "Data for JetBrains editors such as IntelliJ, including older versions. Remove old versions from JetBrains Toolbox.",
        ["vscode-extensions"] = "Add-ons installed in VS Code. Remove the ones you no longer use.",
        ["visualstudio-cache"] = "Visual Studio's own data. Manage it from the Visual Studio Installer.",
        ["playwright-go-browsers"] = "Web browsers downloaded for automated testing in Go projects. They download again when tests need them.",
        ["playwright-browsers"] = "Web browsers downloaded for automated testing. They download again when tests need them.",
        ["puppeteer-browsers"] = "Web browsers downloaded for automated testing. They download again when needed.",
        ["rustup-toolchains"] = "Installed versions of the Rust language. Remove versions you no longer use.",
        ["nvm-versions"] = "Installed versions of Node.js. Remove versions you no longer use.",
        ["fnm-versions"] = "Installed versions of Node.js. Remove versions you no longer use.",
        ["pipx-venvs"] = "Python programs you installed. Uninstall the ones you no longer use.",
        ["ruby-gems"] = "Installed Ruby libraries. Uninstall the ones you no longer use.",
        ["dotnet-tools"] = ".NET programs you installed. Uninstall the ones you no longer use.",
        ["flatpak-user"] = "Apps and the shared parts they run on. Unused shared parts can go; apps are your call.",
        ["flutter-sdk"] = "The Flutter development kit. Remove it only if you no longer build Flutter apps.",
        ["unity-editors"] = "Installed versions of the Unity editor. Remove old versions from Unity Hub.",
        ["godot-cache"] = "Godot editor data and templates. Remove versions you no longer use.",
        ["xcode-archives"] = "Saved builds of apps you shipped. Keep the ones for versions people still use; they are needed to read crash reports.",

        // ---- Your call: your own files --------------------------------------
        ["downloads"] = "Files you downloaded. Often old installers you no longer need, but only you can tell.",
        ["windows-recall"] = "Pictures Windows Recall took of your screen, so you can find things again. Delete or limit them in Windows' Recall settings.",
        ["iphone-backups"] = "Backups of your iPhone or iPad, with photos and messages. Old ones for phones you no longer have are often the biggest win.",
        ["iphone-backups-mac"] = "Backups of your iPhone or iPad, with photos and messages. Old ones for phones you no longer have are often the biggest win.",
        ["iphone-backups-itunes"] = "Backups of your iPhone or iPad, with photos and messages. Old ones for phones you no longer have are often the biggest win.",
        ["recycle-bin"] = "Files you already deleted. Empty it once you are sure you will not want them back.",
        ["trash"] = "Files you already deleted. Empty it once you are sure you will not want them back.",
        ["firefox-cache"] = "Firefox's saved web pages. Clear it from Firefox's settings while Firefox is open.",
    };

    /// <summary>The explanation for a location, or null for one not in any table.</summary>
    public static string? For(string locationId)
    {
        if (Explanations.TryGetValue(locationId, out var text)) return text;

        if (locationId.StartsWith(ChromiumAppCacheProvider.SiteDataPrefix, StringComparison.Ordinal))
            return "Offline data websites saved in this browser profile. Clearing it can sign you out; remove big sites in the browser.";

        if (locationId.StartsWith(GeckoAppCacheProvider.IdPrefix, StringComparison.Ordinal))
            return "Web pages the app saved to open them faster. It downloads them again as you browse.";

        if (locationId.StartsWith(SteamLibraryProvider.IdPrefix, StringComparison.Ordinal))
            return Explanations["steam-shadercache"];

        if (locationId.StartsWith(UpdaterCacheProvider.IdPrefix, StringComparison.Ordinal))
            return SafePrefix + "installers an app kept after updating itself. Next time it downloads a whole update instead of a smaller one.";

        if (locationId.StartsWith(AndroidStudioCacheProvider.IdPrefix, StringComparison.Ordinal))
            return "Android Studio's caches, indexes and logs. A folder for a version you no longer run can go; the current one rebuilds slowly.";

        if (ImageAiInstallProvider.ToolName(locationId) is { } tool)
            return $"Image-generation models for {tool}. They do not come back by themselves: remove the ones you no longer use in {tool}.";

        // WSL distributions are found at runtime, one id per distribution.
        return locationId.StartsWith("wsl-", StringComparison.OrdinalIgnoreCase)
            ? "A complete Linux system, with every file saved inside it. Remove only one you no longer use."
            : null;
    }

    /// <summary>Every explained id, so a missing or orphaned one fails a test.</summary>
    public static IReadOnlyCollection<string> Ids => Explanations.Keys;
}
