using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

/// <summary>
/// A Model Context Protocol server over stdio: <c>sparewise mcp</c>.
///
/// Implements the small subset agents use (initialize, tools/list, tools/call,
/// ping) directly, rather than through an SDK, so it survives trimming and adds
/// no dependency. Every tool runs the same code as the CLI commands.
///
/// Rules:
/// - stdout carries the protocol, one JSON message per line. Anything a tool
///   prints is captured, so nothing can corrupt the stream.
/// - apply_plan from an agent is never a person's confirmation. It runs only if
///   the policy allows unattended, reversible plans; otherwise the result says
///   what the person must run themselves.
/// - Text from the disk is returned only as JSON string values.
/// </summary>
internal static class McpServer
{
    private static readonly string[] SupportedVersions = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    public static async Task<int> RunAsync()
    {
        var stdout = Console.Out;
        using var stdin = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        // The reader above keeps the protocol pipe. Programs a tool starts (git, winget, npm...) get NUL as their
        // input instead: with the server waiting for the next message on that pipe, Windows holds every new process
        // that would inherit it until a message arrives, and stale_worktrees hung for good. They also can never
        // swallow a message meant for the server.
        GiveChildrenNulInput();
        DevStorage.Core.Scanning.KnownLocationScanner.ReuseRecentFor = TimeSpan.FromMinutes(5);

        // Each call's output goes to its own buffer, so calls can run side by side; anything written outside a call
        // goes to stderr, never into the protocol stream.
        Console.SetOut(new RoutedWriter(CallOut, Console.Error));
        Console.SetError(new RoutedWriter(CallError, Console.Error));
        Routed = true;

        // One slow tool (a full scan takes a minute) used to hold up every call behind it. Up to four read-only calls
        // now run at once; a tool that changes the disk waits for those and runs alone.
        var writing = new SemaphoreSlim(1);
        var pending = new List<Task>();
        string? line;
        while ((line = await stdin.ReadLineAsync()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var message = line;
            pending.Add(Task.Run(async () =>
            {
                string? response;
                try
                {
                    using (await Gate.EnterAsync(ChangesDiskCall(message)))
                        response = await HandleAsync(message);
                }
                catch (JsonException)
                {
                    response = Error(null, -32700, "Parse error");
                }
                catch (Exception ex)
                {
                    // Anything else still gets an answer: a call that never returns leaves the assistant waiting forever.
                    // (A notification, with no id, gets no answer, as JSON-RPC says.)
                    response = RequestId(message) is { } failedId ? Error(failedId, -32603, $"Internal error: {ex.Message}") : null;
                }

                if (response is null) return;
                await writing.WaitAsync();
                try
                {
                    await stdout.WriteLineAsync(response);
                    await stdout.FlushAsync();
                }
                finally { writing.Release(); }
            }));
            pending.RemoveAll(t => t.IsCompleted);
        }

        await Task.WhenAll(pending);
        return 0;
    }

    private static void GiveChildrenNulInput()
    {
        if (!OperatingSystem.IsWindows()) return;
        var inherit = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), InheritHandle = true };
        var nul = CreateFileW("NUL", 0x80000000 /* GENERIC_READ */, 3 /* share read and write */, ref inherit, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
        if (nul == IntPtr.Zero || nul == new IntPtr(-1)) return;
        SetStdHandle(-10 /* STD_INPUT_HANDLE */, nul);   // kept open for the life of the server
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public bool InheritHandle; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SecurityAttributes security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int which, IntPtr handle);

    private static readonly AsyncLocal<TextWriter?> CallOut = new(), CallError = new();
    private static bool Routed;
    private static readonly CallGate Gate = new(4);

    /// <summary>A tools/call of a tool that changes the disk (unknown or unreadable messages count as not).</summary>
    internal static bool ChangesDiskCall(string message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            if (!root.TryGetProperty("method", out var m) || m.GetString() != "tools/call") return false;
            if (!root.TryGetProperty("params", out var p) || !p.TryGetProperty("name", out var n)) return false;
            var name = n.GetString();
            return Tools.Any(t => t.Name == name && t.ChangesDisk);
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Sends writes to the current call's writer (an <see cref="AsyncLocal{T}"/>, so it follows the call into its own tasks).</summary>
    private sealed class RoutedWriter(AsyncLocal<TextWriter?> target, TextWriter fallback) : TextWriter
    {
        private TextWriter Current => target.Value ?? fallback;
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) { var w = Current; lock (w) w.Write(value); }
        public override void Write(string? value) { var w = Current; lock (w) w.Write(value); }
        public override void Write(char[] buffer, int index, int count) { var w = Current; lock (w) w.Write(buffer, index, count); }
        public override void WriteLine(string? value) { var w = Current; lock (w) w.WriteLine(value); }
        public override void Flush() => Current.Flush();
    }

    /// <summary>Up to N calls at once; an exclusive call waits until it holds every place.</summary>
    internal sealed class CallGate(int places)
    {
        private readonly SemaphoreSlim _places = new(places);
        private readonly SemaphoreSlim _exclusive = new(1);

        public async Task<IDisposable> EnterAsync(bool exclusive)
        {
            if (!exclusive)
            {
                await _places.WaitAsync();
                return new Leave(() => _places.Release());
            }
            await _exclusive.WaitAsync();
            for (var i = 0; i < places; i++) await _places.WaitAsync();
            return new Leave(() => { _places.Release(places); _exclusive.Release(); });
        }

        private sealed class Leave(Action leave) : IDisposable
        {
            private int _done;
            public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) leave(); }
        }
    }

    internal static async Task<string?> HandleAsync(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var root = doc.RootElement;

        var id = root.TryGetProperty("id", out var idElement) ? idElement.Clone() : (JsonElement?)null;
        var method = root.TryGetProperty("method", out var m) ? m.GetString() : null;

        // Notifications (no id) get no response.
        if (id is null) return null;

        return method switch
        {
            "initialize" => Initialize(id.Value, root),
            "ping" => Result(id.Value, w => { w.WriteStartObject(); w.WriteEndObject(); }),
            "tools/list" => Result(id.Value, WriteTools),
            "tools/call" => await CallToolAsync(id.Value, root),
            _ => Error(id, -32601, $"Method not found: {method}")
        };
    }

    /// <summary>The connected assistant, as it named itself; recorded with each change it makes.</summary>
    internal static string ClientName { get; private set; } = "an MCP agent";

    /// <summary>The protocol version agreed at initialize; the newest supported until a client says otherwise.</summary>
    internal static string ProtocolVersion { get; private set; } = SupportedVersions[0];

    /// <summary>
    /// Tool results carry <c>structuredContent</c> (the same JSON as an object) from protocol 2025-06-18 on; older
    /// clients get the text only, as before. Versions are dates, so the string order is the age order.
    /// </summary>
    internal static bool SupportsStructuredContent(string protocolVersion) =>
        string.CompareOrdinal(protocolVersion, "2025-06-18") >= 0;

    private static string Initialize(JsonElement id, JsonElement root)
    {
        var requested = root.TryGetProperty("params", out var p) && p.TryGetProperty("protocolVersion", out var v)
            ? v.GetString()
            : null;

        var version = requested is not null && SupportedVersions.Contains(requested) ? requested : SupportedVersions[0];
        ProtocolVersion = version;

        // Who is connected, so every change it makes is recorded under its name.
        if (root.TryGetProperty("params", out var ps) && ps.TryGetProperty("clientInfo", out var ci) &&
            ci.TryGetProperty("name", out var cn) && cn.GetString() is { Length: > 0 } client)
            ClientName = new string(client.Where(c => !char.IsControl(c)).Take(80).ToArray()).TrimStart('-', ' ') is { Length: > 0 } clean ? clean : ClientName;

        return Result(id, w =>
        {
            w.WriteStartObject();
            w.WriteString("protocolVersion", version);
            w.WriteStartObject("capabilities");
            w.WriteStartObject("tools");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartObject("serverInfo");
            w.WriteString("name", "sparewise");
            w.WriteString("version", typeof(McpServer).Assembly.GetName().Version?.ToString() ?? "0");
            w.WriteEndObject();
            w.WriteString("instructions", Instructions);
            w.WriteEndObject();
        });
    }

    /// <summary>What every connected assistant is told: when to use this server, which tool answers what, and the rules.</summary>
    internal const string Instructions =
        "Sparewise answers questions about this Windows PC's disk space and frees space; a person confirms every change or it can be undone. " +
        "Use it when the person asks why a drive is full, what is using space, what a folder is, whether something " +
        "can be deleted, whether their files are backed up, or how to free space.\n" +
        "Which tool: why the drive fills -> why_filling; what is using space -> scan (caches, tools, AI models) and " +
        "drive_map (every folder); can it come back -> can_it_come_back; what is this folder or can I delete it -> " +
        "explain_folder; backups -> backup_status; free space -> plan_free_space (rebuilding caches) or plan_compress " +
        "(shrinks unused folders, deletes nothing); apps -> installed_apps; Windows files -> windows_items; " +
        "phones -> phone_backups; OneDrive -> onedrive_space.\n" +
        "Projects (ask for the projects folder): packages kept twice -> node_copies and python_copies; idle projects worth " +
        "hibernating -> idle_projects; git history to pack -> git_loose; model files copied into projects -> project_models. " +
        "Old editor extensions -> editor_leftovers. Find files by name, size, kind or age -> find_files; what kinds of files fill a folder -> file_types.\n" +
        "Slow PC -> why_slow, then follow its nextSteps (each names an existing tool, or says the person decides); " +
        "memory -> memory_report. Never offer to empty memory or clean the registry: it does not make a PC faster.\n" +
        "Startup programs, Windows junk, npm tools and WSL disks -> system_actions, then plan_system_actions and " +
        "apply_system_actions (always give a reason the person will read; it is recorded with your name).\n" +
        "Speed: a full scan takes about a minute; plan and overview tools called within five minutes reuse its sizes and " +
        "answer in seconds, so there is no need to scan again before planning.\n" +
        "Rules: read and plan freely. Any change goes plan -> apply; apply_plan runs only when the person's policy " +
        "allows unattended reversible plans, otherwise give the person the command it returns. Nothing an agent can " +
        "do is permanent. Never call the person's own files safe to delete: OnlyHere means not known to exist " +
        "anywhere else, and NoneSeen means no backup this tool can see, not proof of none. For folders the tool does " +
        "not know (explain_folder known=false), say so rather than guess. Removing programs, AI models and phone " +
        "backups is done by the person with each app's own route, which the tools return.";

    /// <summary>
    /// Every tool, with whether it changes the disk. That one column is the source of <c>readOnlyHint</c> and must say
    /// the same as the table in AGENTS.md ("Changes the disk?"), which a test checks. Housekeeping never counts:
    /// a read-only tool changes nothing, not even the tool's own expired items.
    /// </summary>
    internal static readonly (string Name, string Description, (string Name, string Type, string Description, bool Required)[] Args, bool ChangesDisk)[] Tools =
    [
        ("scan", "Scan developer and AI storage. Read-only. Returns items with sizes, rule-based verdicts, evidence and regrowth.", [], false),
        ("plan_free_space", "Propose removing regenerating caches to free a target size. Changes nothing.",
            [("free", "string", "Target such as \"20GB\" or \"500MB\".", true),
             ("only", "string", "Optional comma-separated location ids to restrict the plan to.", false)], false),
        ("plan_compress", "Propose compressing cold, compressible folders in place (frees space now, removes nothing). Changes nothing.",
            [("only", "string", "Optional comma-separated location ids.", false)], false),
        ("apply_plan", "Apply a plan by id. Runs only if the user's policy allows unattended reversible plans; otherwise returns the command for the user to run.",
            [("plan_id", "string", "The planId returned by a plan tool.", true)], true),
        ("undo_run", "Put back everything a run moved or compressed.",
            [("run_id", "string", "The runId returned by apply_plan.", true)], true),
        ("list_held", "List what is set aside in the undo window: moved out of the way, still on disk, and can be put back with undo_run. Read-only.", [], false),
        ("autopilot_check", "Given a free-space floor, propose compression (frees space now) and, if still short, removal (frees space on release). Changes nothing; apply the returned plans with apply_plan.",
            [("floor", "string", "Free space to keep, such as \"50GB\".", true)], false),
        ("downloads_report", "Large files in Downloads with the address Windows recorded for each (usually re-downloadable; availability not checked). Read-only.", [], false),
        ("stale_worktrees", "Extra git worktrees under a folder (often left by AI coding agents); those merged and clean come with git's own removal command. Never suggests one with uncommitted work. Read-only.",
            [("projects_root", "string", "Folder containing the repositories.", true)], false),
        ("docker_reclaimable", "What Docker itself says is reclaimable (images, containers, volumes, build cache) with Docker's own prune commands, and each image with how many containers use it and when one last ran; images no container was made from come with Docker's remove command. Needs Docker running. Read-only.", [], false),
        ("ai_models", "Local AI models one by one (Ollama, Hugging Face, LM Studio) with size, when each was last loaded, older versions kept beside the current one and their size, and the tool's own remove command; alsoIn names another tool that keeps the same weights; ollamaUnused counts Ollama files no model uses (Ollama removes them when it starts); unfinished lists downloads that stopped part way (a day or more untouched) with how to resume them. Read-only.", [], false),
        ("ai_tools", "Each AI tool on this PC (Claude, Codex, Cursor, Windsurf, Copilot, Cline, Ollama, LM Studio, Hugging Face and more): whether it is running now, how much its folders hold, and how much that grew over the last 7 days of scans. From stored history and running program names; never ends a program. Read-only.", [], false),
        ("growth", "What grew most over the last N days, from stored scan history. Read-only.",
            [("days", "string", "Span in days, for example \"30\". Default 30.", false)], false),
        ("large_media", "Largest videos, recordings and raw photos in Videos, Pictures, Desktop and Documents, plus files saved more than once. The person's own files: report only. Read-only.",
            [("duplicates", "string", "\"no\" to skip the slower duplicate check.", false)], false),
        ("drive_map", "Every folder under a drive or folder with its size, largest first. Lists folders only; opens no file. Read-only.",
            [("root", "string", "Drive or folder to map, for example D: or a folder path. Default: the system drive.", false), ("depth", "string", "Levels of folders to return, 1 to 10. Default 2.", false)], false),
        ("installed_apps", "Installed Windows programs by size, with when each was last used. Removing one needs the person: it runs the app's own uninstaller. Read-only.", [], false),
        ("windows_items", "Large Windows items (hibernation file, previous Windows, update downloads, Delivery Optimization, thumbnails, error reports, Recycle Bin, browser data) with Windows' own way to reduce each. The person does it with Windows' tools. Read-only.", [], false),
        ("cache_limits", "What keeps caches from growing back: Gradle's cache retention (Gradle's defaults, or a setting made here), Docker's build cache limit, and whether Visual Studio keeps every installer package it downloaded (the HKLM policy and the folder's size), with where to change each. Changing them needs the person at a console. Read-only.", [], false),
        ("unused_nuget", "Report cached NuGet package versions no project under a folder uses. Read-only.",
            [("projects_root", "string", "Folder containing the user's .NET projects.", true)], false),
        ("can_it_come_back", "The drive in four parts: Rebuilds (comes back by itself), Downloadable (can be installed or downloaded again), Windows, OnlyHere (not known to exist anywhere else; never removed by this tool). Totals, with the biggest folders of every part except OnlyHere. Maps the drive (about a minute). Read-only.",
            [("root", "string", "Drive or folder. Default: the system drive.", false)], false),
        ("backup_status", "Whether the person's own folders (Desktop, Documents, Pictures, Videos, Music) have a backup this tool can see: OneDrive folder backup or File History in the last 30 days. NoneSeen is not proof of no backup. Read-only.", [], false),
        ("explain_folder", "What a folder is in plain words and the right way to deal with it: SafeToClear, UseItsTool, Yours or LeaveAlone. Unknown folders get known=false rather than a guess. Read-only.",
            [("path", "string", "Full path of the folder.", true)], false),
        ("weekly_summary", "The last seven days in a few facts, from stored scans: how free space changed, what grew most, AI models unused for 90 days, the part of package caches unused for 90 days, caches that fill up again within a week with what lasts longer, and whether there is room for the next Windows update. Read-only.", [], false),
        ("why_filling", "When the drive may be full at the current rate and which caches and tools grow fastest per week, from stored scan history, with free space day by day for the last 30 days (freeSpaceByDay: did a clean-up really give space back, and did it stay?). Says when most growth is outside what is tracked. Read-only.", [], false),
        ("phone_backups", "iPhone and iPad backups on this PC with device, model, last backup date and size. Removed only in Apple's own screens; a backup may be the only copy of an old phone. Read-only.", [], false),
        ("onedrive_space", "OneDrive totals: downloaded, already online-only, and how much unchanged for a month could stay in the cloud only. Totals only; the person makes files online-only in the window. Read-only.", [], false),
        ("used_installers", "Installers in Downloads for programs that are already installed (strict name match). Read-only.", [], false),
        ("browser_extensions", "Edge, Chrome and Brave extensions per profile with size and where in the browser to remove each. Read-only.", [], false),
        ("app_updates", "Installed apps with a newer version in winget (community source), with the command that updates each. Read-only: never updates anything.", [], false),
        ("test_browsers", "Browser builds Puppeteer and Playwright downloaded for automated tests, each with size and whether it is the newest of its kind; older builds only serve projects still on an older Puppeteer or Playwright, which can download them again (getBackCommand). Read-only.", [], false),
        ("cache_age", "How much of each package cache (npm, pip, uv, Yarn, NuGet, Gradle, Maven, Cargo, Go) has not been used for 90 days. Only where this PC records it; otherwise says so and claims nothing. Read-only.", [], false),
        ("model_share", "Model weights kept twice by two tools (Ollama, LM Studio, Hugging Face) and what storing them once would save. Both tools keep working and it can be undone; doing it needs the person at the console: sparewise models share --apply. Read-only.", [], false),
        ("wsl_caches", "Caches inside running WSL distributions (npm, pip, uv, pnpm, Yarn, Hugging Face, Go, Cargo, Gradle, Maven, NuGet, Bun, apt, test browsers), each with size and the Linux command that clears it inside WSL. Distributions that are not running are not started. Space freed inside returns to Windows once the disk is sparse (system_actions wsl-sparse). Read-only.", [], false),
        ("node_copies", "How much of the node_modules folders under a projects folder is the same npm package at the same version stored again in each project, with the biggest repeats. pnpm keeps one copy for all projects. Top level of each node_modules only, so a floor; folders pnpm already manages are skipped. Read-only.",
            [("path", "string", "Full path of the folder that holds the projects.", true)], false),
        ("python_copies", "How much of the Python virtual environments under a projects folder is the same package at the same version installed again in each one (sizes from each package's RECORD), biggest first. uv keeps one copy and links it into every environment; environments uv made are skipped. Read-only.",
            [("path", "string", "Full path of the folder that holds the projects.", true)], false),
        ("editor_leftovers", "Extension folders VS Code, Insiders, Cursor and Windsurf no longer use: older versions kept after updates and installs that did not finish, checked against every profile's extension list; unchanged for two days; JetBrains IDE version folders a newer version replaced, unused 30 days (editor JetBrains); stateBackups: editors' second copy of their state database. The person removes them from Reports in the window. Read-only.", [], false),
        ("git_loose", "Git repositories under a projects folder with 50 MB or more of loose objects (each object saved separately), with git's own command that packs them (git gc). The history stays complete; how much packing saves depends on the content. Read-only.",
            [("path", "string", "Full path of the folder that holds the repositories.", true)], false),
        ("idle_projects", "Projects under a folder unchanged for 180 days (or days) that still hold build output, with how much rebuilds and the command that hibernates each (packs it into one verified archive without what rebuilds; needs the person). Read-only.",
            [("path", "string", "Full path of the folder that holds the projects.", true), ("days", "string", "Unchanged for at least this many days, for example \"365\" (default 180).", false)], false),
        ("project_models", "Model weights (.gguf, .safetensors, .onnx, .pt...) copied into project folders that are byte for byte a file Ollama, LM Studio or the Hugging Face cache already keeps (SHA-256), so they take the space twice. Report only. Read-only.",
            [("path", "string", "Full path of the folder that holds the projects.", true)], false),
        ("find_files", "Search files under a folder with the drive map's query language: plain words match names; >1GB, <10MB; *.iso or ext:iso,zip; type:video|archive|installer|picture|music|model|code|document|disk (disk = vhdx, vmdk, iso, img); old:1y (last write) and unused:6mo (last write, and last access only when Windows keeps it); in:Downloads. Returns the largest matches with path, size, kind and dates, plus the count and size of all matches. Folder listings only; deleting stays with the person. Read-only.",
            [("query", "string", "The query, for example \"type:video >1GB unused:6mo\".", true), ("path", "string", "Full path of the folder to search (default: the person's own folder).", false), ("limit", "string", "Most files to return, for example \"50\" (default 200).", false)], false),
        ("file_types", "Bytes and file counts by kind under a folder: videos, pictures, music, archives, installers, disk images, AI models, code and build output, documents, other. Folder listings only. Read-only.",
            [("path", "string", "Full path of the folder (default: the person's own folder).", false)], false),
        ("file_ages", "How much of a folder was last changed when, in five spans: under 1 month, 1-6 months, 6-12 months, 1-3 years, over 3 years (bytes and files each). By the last-changed date, which Windows always keeps. Folder listings only. Read-only.",
            [("path", "string", "Full path of the folder (default: the person's own folder).", false)], false),
        ("android_sdk", "Android SDK parts one by one: emulator system images, NDK versions, platforms and build tools, each with size, whether it is the newest of its kind, and the sdkmanager command that removes it (removeCommand). Older ones can be downloaded again through Android Studio. Read-only.", [], false),
        ("old_runtimes", "Node versions (nvm, fnm, Volta), Java JDKs, Python versions (pyenv, uv, python.org installer) and Rust toolchains (rustup) with size, which is in use, which have a newer patch installed, and the command that removes each. Read-only.", [], false),
        ("installed_games", "Steam, Epic Games and Xbox games with size, last played and how to remove each with its own launcher. Read-only.", [], false),
        ("storage_sense", "Whether Windows' own automatic cleanup (Storage Sense) is on, and the page to change it. Read-only.", [], false),
        ("why_slow", "Why the PC may feel slow and how to make it faster, from what Windows records: system drive nearly full, memory short or a program growing for days, a big browser, power saving while plugged in, a restart waiting for updates or a week without one, many startup programs. nextSteps names the existing tool to call for each (free_space_goal with the size, plan_system_actions after the person picks startup programs, memory_report), or what only the person can do (personDecides). Read-only itself; no booster tricks.", [], false),
        ("pc_health", "What went wrong on this PC in the last 30 days, from the logs Windows keeps (the same records as Reliability Monitor): blue screens, shutdowns without warning, programs that crashed or stopped responding, and Windows or Store updates that failed, each grouped with a count and dates; and each laptop battery with what it holds now as a share of new (worn below 80%) and its charge cycles. Read-only; reports what happened and never guesses the cause.", [], false),
        ("memory_report", "What is using memory: free and total memory, whether memory is short (Windows' own counts), and the programs using the most, marking those that start with Windows. aiAgents counts each AI agent (Claude, Codex, Cursor, Ollama...) with everything it started (dev servers, Node, Python); leftRunning names developer processes still running after what started them closed. Read-only; never ends a program and never empties memory, because emptying Windows' cache does not make a PC faster.", [], false),
        ("system_actions", "Changes an agent can plan besides files: startup programs to turn off or on, Windows junk to move to the Recycle Bin, npm command-line tools to uninstall, WSL disks that never give space back. Each comes with the exact request to pass to plan_system_actions and whether the person's policy lets it run unattended. Read-only.", [], false),
        ("plan_system_actions", "Plan system actions. Each request is action:target from system_actions, such as startup-off:Discord, npm-uninstall:jest, clean-junk, wsl-sparse:Ubuntu, cache-unused:npm-cache, model-share. Changes nothing; returns a planId. All requests are checked first: if any cannot be planned, nothing is planned and the problems are returned.",
            [("actions", "string", "Comma-separated requests, for example \"startup-off:Discord,clean-junk\".", true)], false),
        ("apply_system_actions", "Apply a system action plan. Runs only the kinds the person's policy lists under unattendedActions; otherwise nothing runs and the person can apply it with the returned command. Each step is checked again first. Recorded with your name and reason; startup switches and npm uninstalls can be undone with undo_system_actions.",
            [("plan_id", "string", "The planId from plan_system_actions.", true), ("reason", "string", "Why, in one sentence the person will read later.", true)], true),
        ("undo_system_actions", "Put back what a system action run did: startup switches flipped back, npm tools installed again at the same version. Junk is restored from the Recycle Bin by the person.",
            [("run_id", "string", "The runId from apply_system_actions.", true)], true),
        ("free_space_goal", "Free a set amount in one request: plans with the engine (only caches that rebuild by themselves, your excluded folders respected, as little as possible), applies only if the person's policy allows unattended changes, then measures the result and says whether the goal was reached. When the policy does not allow it, nothing changes and the planId plus the command for the person are returned. Use storage_overview first to explain.",
            [("size", "string", "How much to free, such as \"20GB\".", true)], true),
        ("storage_overview", "Why is the drive full: the drive in parts (rebuilds by itself, AI models, containers and virtual disks, editors and project files, other caches, Windows apps and your files, free), the biggest items, and one plain sentence. Start here for \"what is using my disk\". Scans known locations (seconds). Read-only.", [], false),
        ("machine_status", "One summary of this PC for monitoring: free space, days until full, what could be freed, what is set aside, the last change an agent made, and what the policy allows, with alerts. Does not scan. Read-only.", [], false),
        ("fleet_status", "Every machine that writes its status to a shared folder (report --to FOLDER --schedule weekly on each), most in need first: free space, days until full, what could be freed, alerts, and machines that stopped reporting. Read-only.",
            [("folder", "string", "The shared folder the machines write to.", true)], false),
        ("system_action_runs", "Every system action run on this PC: when, by which agent, why, and what each step did. Read-only.", [], false)
    ];

    private static void WriteTools(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteStartArray("tools");
        foreach (var (name, description, args, changesDisk) in Tools)
        {
            w.WriteStartObject();
            w.WriteString("name", name);
            w.WriteString("description", description);
            w.WriteStartObject("inputSchema");
            w.WriteString("type", "object");
            w.WriteStartObject("properties");
            foreach (var a in args)
            {
                w.WriteStartObject(a.Name);
                w.WriteString("type", a.Type);
                w.WriteString("description", a.Description);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteStartArray("required");
            foreach (var a in args.Where(a => a.Required)) w.WriteStringValue(a.Name);
            w.WriteEndArray();
            w.WriteEndObject();

            // From the table's one column, so the hint and AGENTS.md cannot drift apart.
            w.WriteStartObject("annotations");
            w.WriteBoolean("readOnlyHint", !changesDisk);
            w.WriteBoolean("destructiveHint", false);   // no agent-reachable action is permanent
            w.WriteEndObject();

            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private const string PersonCanApprove = "While the plan is current, a person can approve it on Home in the Sparewise window, or run it by typing: ";

    private static async Task<string> CallToolAsync(JsonElement id, JsonElement root)
    {
        var p = root.GetProperty("params");
        var name = p.GetProperty("name").GetString();
        var arguments = p.TryGetProperty("arguments", out var a) ? a : default;

        // An agent's value goes into the command line as a value, never as an option: "--unschedule" given as a
        // folder would otherwise be read as that option by a tool marked read-only. Such a value is refused.
        string? optionLike = null;
        string Arg(string key)
        {
            var value = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? ""
                : "";
            if (value.StartsWith('-')) optionLike ??= key;
            return value;
        }

        string[]? cliArgs = name switch
        {
            "scan" => ["--json"],
            "plan_free_space" => Build(["plan", "--free", Arg("free"), "--json"], Arg("only")),
            "plan_compress" => Build(["plan", "--compress", "--json"], Arg("only")),
            "apply_plan" => ["apply", Arg("plan_id"), "--json"],
            "undo_run" => ["undo", Arg("run_id"), "--json"],
            "list_held" => ["held", "--json"],
            "autopilot_check" => ["autopilot", "--floor", Arg("floor"), "--json"],
            "downloads_report" => ["downloads", "--json"],
            "stale_worktrees" => ["worktrees", Arg("projects_root"), "--json"],
            "docker_reclaimable" => ["docker", "--json"],
            "ai_models" => ["models", "--json"],
            "cache_limits" => ["limits", "--json"],
            "ai_tools" => ["ai-tools", "--json"],
            "growth" => ["growth", "--days", Arg("days") is { Length: > 0 } days ? days : "30", "--json"],
            "large_media" => Arg("duplicates") == "no" ? ["media", "--no-duplicates", "--json"] : ["media", "--json"],
            "drive_map" => Arg("root") is { Length: > 0 } mapRoot
                ? ["map", mapRoot, "--depth", Arg("depth") is { Length: > 0 } d ? d : "2", "--json"]
                : ["map", "--depth", Arg("depth") is { Length: > 0 } d2 ? d2 : "2", "--json"],
            "installed_apps" => ["apps", "--json"],
            "windows_items" => ["system", "--json"],
            "unused_nuget" => ["unused-nuget", Arg("projects_root"), "--json"],
            "can_it_come_back" => Arg("root") is { Length: > 0 } cbRoot ? ["comeback", cbRoot, "--json"] : ["comeback", "--json"],
            "backup_status" => ["backups", "--json"],
            "explain_folder" => ["explain", Arg("path"), "--json"],
            "why_filling" => ["why-filling", "--json"],
            "weekly_summary" => ["week", "--json"],
            "phone_backups" => ["phone-backups", "--json"],
            "onedrive_space" => ["onedrive", "--json"],
            "used_installers" => ["installers", "--json"],
            "installed_games" => ["games", "--json"],
            "old_runtimes" => ["runtimes", "--json"],
            "test_browsers" => ["test-browsers", "--json"],
            "android_sdk" => ["android-sdk", "--json"],
            "wsl_caches" => ["wsl-caches", "--json"],
            "model_share" => ["models", "share", "--json"],
            "cache_age" => ["cache-age", "--json"],
            "node_copies" => ["node-copies", Arg("path"), "--json"],
            "python_copies" => ["py-copies", Arg("path"), "--json"],
            "editor_leftovers" => ["editor-leftovers", "--json"],
            "git_loose" => ["git-loose", Arg("path"), "--json"],
            "project_models" => ["project-models", Arg("path"), "--json"],
            "idle_projects" => ["idle-projects", Arg("path"), "--days", Arg("days") is { Length: > 0 } dd ? dd : "180", "--json"],
            "find_files" => Arg("path") is { Length: > 0 } fp
                ? ["find", Arg("query"), fp, "--limit", Arg("limit") is { Length: > 0 } fl ? fl : "200", "--json"]
                : ["find", Arg("query"), "--limit", Arg("limit") is { Length: > 0 } fl2 ? fl2 : "200", "--json"],
            "file_types" => Arg("path") is { Length: > 0 } tp ? ["types", tp, "--json"] : ["types", "--json"],
            "file_ages" => Arg("path") is { Length: > 0 } ap ? ["ages", ap, "--json"] : ["ages", "--json"],
            "app_updates" => ["app-updates", "--json"],
            "browser_extensions" => ["extensions", "--json"],
            "storage_sense" => ["storage-sense", "--json"],
            "memory_report" => ["memory", "--json"],
            "pc_health" => ["health", "--json"],
            "why_slow" => ["slow", "--json"],
            "system_actions" => ["actions", "list", "--json"],
            "plan_system_actions" => ["actions", "plan", .. Arg("actions").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), "--json"],
            "apply_system_actions" => ["actions", "apply", Arg("plan_id"), "--by", ClientName, "--reason", Arg("reason"), "--json"],
            "undo_system_actions" => ["actions", "undo", Arg("run_id"), "--by", ClientName, "--json"],
            "system_action_runs" => ["actions", "runs", "--json"],
            "machine_status" => ["status", "--json"],
            "storage_overview" => ["overview", "--json"],
            "free_space_goal" => ["free", Arg("size"), "--json"],
            "fleet_status" => ["report", "--summary", Arg("folder"), "--json"],
            _ => null
        };

        if (cliArgs is null) return Error(id, -32602, $"Unknown tool: {name}");
        if (optionLike is not null) return Error(id, -32602, $"The value of '{optionLike}' may not start with '-'.");

        // Measurements are reused for a few minutes between calls (KnownLocationScanner.ReuseRecentFor). An explicit
        // scan measures fresh. A tool that changes the disk runs alone (CallGate) with no reuse at all, since
        // free_space_goal measures again after applying, and everything kept is dropped afterwards.
        var changesDisk = Tools.Any(t => t.Name == name && t.ChangesDisk);
        if (name == "scan" || changesDisk) DevStorage.Core.Scanning.KnownLocationScanner.ForgetRecent();
        var reuse = DevStorage.Core.Scanning.KnownLocationScanner.ReuseRecentFor;
        if (changesDisk) DevStorage.Core.Scanning.KnownLocationScanner.ReuseRecentFor = TimeSpan.Zero;
        (int ExitCode, string Output, string Errors) captured;
        try { captured = await CaptureAsync(cliArgs); }
        finally
        {
            if (changesDisk)
            {
                DevStorage.Core.Scanning.KnownLocationScanner.ReuseRecentFor = reuse;
                DevStorage.Core.Scanning.KnownLocationScanner.ForgetRecent();
            }
        }
        var (exitCode, output, errors) = captured;

        // Agents get the refusal in words, plus what the person can do.
        if (name == "apply_system_actions" && exitCode == 3 && !output.Contains("\"run\"", StringComparison.Ordinal))
            errors = (errors + $" A person can run it by typing:  sparewise actions apply {Arg("plan_id")}").Trim();
        // A plan an agent made waits on the window's Home with Approve and Dismiss, so the person need not type anything.
        if (name == "free_space_goal" && output.Contains("\"refusal\"", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.Match(output, @"""planId"":\s*""([0-9a-f]+)""") is { Success: true } planMatch)
            errors = (errors + $" {PersonCanApprove} sparewise apply {planMatch.Groups[1].Value}").Trim();
        if (name == "apply_plan" && exitCode == 3)
            errors = (errors + $" {PersonCanApprove} sparewise apply {Arg("plan_id")}").Trim();

        return Result(id, w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", output.Length > 0 ? output : errors);
            w.WriteEndObject();
            if (output.Length > 0 && errors.Length > 0)
            {
                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", errors);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            // The same JSON once more as an object, so an agent reads fields instead of parsing text. The text stays
            // exactly as it was for clients on older protocol versions, which ignore nothing they do not expect.
            if (SupportsStructuredContent(ProtocolVersion) && ParseObject(output) is { } structured)
            {
                w.WritePropertyName("structuredContent");
                structured.WriteTo(w);
            }
            w.WriteBoolean("isError", exitCode is not (0 or 3));
            w.WriteEndObject();
        });
    }

    /// <summary>The CLI's JSON output as an element when it is one JSON object; null for anything else (text, empty, a list).</summary>
    private static JsonElement? ParseObject(string output)
    {
        if (output.Length == 0 || output[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(output);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string[] Build(string[] args, string only) =>
        string.IsNullOrWhiteSpace(only) ? args : [.. args, "--only", only];

    /// <summary>Runs a CLI command in-process with stdout and stderr captured.</summary>
    private static async Task<(int ExitCode, string Output, string Errors)> CaptureAsync(string[] args)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var output = new StringWriter();
        var errors = new StringWriter();

        // In the server, each call writes to its own buffer; called directly (tests), the console is swapped as before.
        if (Routed) { CallOut.Value = output; CallError.Value = errors; }
        else { Console.SetOut(output); Console.SetError(errors); }

        try
        {
            // Plans saved during this call are an agent's, so the window offers them for approval.
            Commands.ForAgent.Value = true;
            var exit = args[0] == "--json"
                ? await Program.ScanForAgentAsync()
                : await Commands.RunAsync(args);
            return (exit, output.ToString().Trim(), errors.ToString().Trim());
        }
        catch (Exception ex)
        {
            return (1, "", $"The tool failed: {ex.Message}");
        }
        finally
        {
            if (Routed) { CallOut.Value = null; CallError.Value = null; }
            else { Console.SetOut(originalOut); Console.SetError(originalError); }
        }
    }

    private static string Result(JsonElement id, Action<Utf8JsonWriter> writeResult)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            id.WriteTo(w);
            w.WritePropertyName("result");
            writeResult(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The request's id, for an error answer; null when the message has none or cannot be read.</summary>
    private static JsonElement? RequestId(string message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message);
            return doc.RootElement.TryGetProperty("id", out var id) ? id.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Error(JsonElement? id, int code, string message)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (id is { } value) value.WriteTo(w); else w.WriteNullValue();
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
