using System.Diagnostics;
using System.Text.Json;

namespace DevStorage.UiTests;

/// <summary>
/// Drives <c>sparewise mcp</c> the way an MCP client does: JSON-RPC,
/// one message per line on stdin/stdout. Sandboxed exactly like the CLI
/// command tests, and every planned path is checked before apply.
/// </summary>
public sealed class McpServerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ds-mcp-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _cache;
    private readonly Process _server;
    private int _nextId;

    public McpServerTests()
    {
        _data = Path.Combine(_root, "data");
        var local = Path.Combine(_root, "local");
        _cache = Path.Combine(local, "npm-cache");
        Directory.CreateDirectory(Path.Combine(_cache, "_cacache"));
        File.WriteAllBytes(Path.Combine(_cache, "_cacache", "blob.bin"), new byte[32 * 1024]);
        Directory.CreateDirectory(_data);

        var start = new ProcessStartInfo(Cli(), "mcp")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["DEVSTORAGE_DATA_DIR"] = _data;
        start.Environment["LOCALAPPDATA"] = local;
        _server = Process.Start(start)!;
    }

    public void Dispose()
    {
        try { _server.StandardInput.Close(); _server.WaitForExit(10_000); } catch (InvalidOperationException) { }
        if (!_server.HasExited) _server.Kill();
        _server.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Cli()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var exe = Path.Combine(dir.FullName, "src", "DevStorage.Cli", "bin", "Release", "net10.0", "sparewise.exe");
            if (File.Exists(exe)) return exe;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Build the CLI in Release first.");
    }

    private JsonElement Call(string method, object? parameters = null)
    {
        var id = ++_nextId;
        var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } });
        _server.StandardInput.WriteLine(request);
        _server.StandardInput.Flush();

        var line = _server.StandardOutput.ReadLine() ?? throw new InvalidOperationException("The server closed.");
        var response = JsonDocument.Parse(line).RootElement;   // every stdout line must be valid JSON-RPC
        Assert.Equal(id, response.GetProperty("id").GetInt32());
        return response;
    }

    private JsonElement Tool(string name, object arguments)
    {
        var result = Call("tools/call", new { name, arguments }).GetProperty("result");
        return result;
    }

    private static string Text(JsonElement toolResult) =>
        toolResult.GetProperty("content")[0].GetProperty("text").GetString()!;

    [Fact]
    public void A_quick_call_is_answered_while_a_slow_one_runs_and_each_keeps_its_own_output()
    {
        // The server answered one call at a time, so a scan (a minute on a real PC) held up every call behind it.
        void Send(int id, string name) => _server.StandardInput.WriteLine(JsonSerializer.Serialize(
            new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name, arguments = new { } } }));
        Send(101, "scan");
        Send(102, "growth");
        _server.StandardInput.Flush();

        var first = JsonDocument.Parse(_server.StandardOutput.ReadLine()!).RootElement;
        var second = JsonDocument.Parse(_server.StandardOutput.ReadLine()!).RootElement;

        Assert.Equal(102, first.GetProperty("id").GetInt32());
        Assert.Equal(101, second.GetProperty("id").GetInt32());
        // Output was not mixed: the scan's document is in the scan's answer only.
        Assert.Contains("devstorage.scan/1", Text(second.GetProperty("result")));
        Assert.DoesNotContain("devstorage.scan/1", Text(first.GetProperty("result")));
        using var growth = JsonDocument.Parse(Text(first.GetProperty("result")));
    }

    [Fact]
    public void A_tool_that_starts_a_program_answers_while_the_server_waits_for_the_next_message()
    {
        // With the server reading its input pipe while a tool ran, Windows held git (which inherited that pipe) until
        // another message arrived: stale_worktrees never answered. Children now get NUL as their input.
        var repos = Path.Combine(_root, "repos", "app");
        Directory.CreateDirectory(repos);
        var init = Process.Start(new ProcessStartInfo("git", "init -q") { WorkingDirectory = repos, UseShellExecute = false, CreateNoWindow = true });
        if (init is null) return;   // no git on this machine
        init.WaitForExit(30_000);

        var reply = Task.Run(() => Tool("stale_worktrees", new { projects_root = Path.Combine(_root, "repos") }));
        Assert.True(reply.Wait(TimeSpan.FromSeconds(60)), "stale_worktrees did not answer within a minute");
        Assert.Contains("devstorage.worktrees/1", Text(reply.Result));
    }

    [Fact]
    public void A_malformed_call_gets_an_error_answer_and_the_server_keeps_working()
    {
        // A tools/call without a name threw inside the server; the caller must get an answer, not wait forever.
        var bad = Call("tools/call", new { arguments = new { } });
        Assert.True(bad.TryGetProperty("error", out var error));
        Assert.Equal(-32603, error.GetProperty("code").GetInt32());

        var growth = Tool("growth", new { });
        Assert.Contains("devstorage.growth/1", Text(growth));
    }

    [Fact]
    public void A_value_that_looks_like_an_option_is_refused_not_passed_on()
    {
        // fleet_status with folder "--unschedule" became "report --summary --unschedule", which removed the scheduled
        // report task from a tool marked read-only. An agent's value is a value, never an option.
        var refused = Call("tools/call", new { name = "fleet_status", arguments = new { folder = "--unschedule" } });
        Assert.True(refused.TryGetProperty("error", out var error));
        Assert.Contains("folder", error.GetProperty("message").GetString());

        var growth = Tool("growth", new { });
        Assert.Contains("devstorage.growth/1", Text(growth));
    }

    [Fact]
    public void It_initialises_and_lists_its_tools()
    {
        var init = Call("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } });
        Assert.Equal("2025-06-18", init.GetProperty("result").GetProperty("protocolVersion").GetString());

        _server.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

        var tools = Call("tools/list").GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()).ToList();

        Assert.Contains("scan", tools);
        Assert.Contains("plan_free_space", tools);
        Assert.Contains("apply_plan", tools);
        Assert.Contains("undo_run", tools);
        Assert.Contains("autopilot_check", tools);
    }

    [Fact]
    public void Only_the_tools_that_change_something_are_marked_as_not_read_only()
    {
        // Clients use readOnlyHint to decide when to ask the person; a read-only tool marked
        // otherwise makes agents ask for nothing (found on a clean VM).
        var writing = Call("tools/list").GetProperty("result").GetProperty("tools").EnumerateArray()
            .Where(t => !t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean())
            .Select(t => t.GetProperty("name").GetString()).Order().ToList();

        Assert.Equal(["apply_plan", "apply_system_actions", "free_space_goal", "undo_run", "undo_system_actions"], writing);
    }

    [Fact]
    public void Read_only_hints_say_the_same_as_the_table_in_AGENTS_md()
    {
        // AGENTS.md's "Changes the disk?" column is what the person reads; readOnlyHint is what the agent's client
        // reads. Both come from one table in the server now; this proves the document kept up with it, both ways.
        var hints = Call("tools/list").GetProperty("result").GetProperty("tools").EnumerateArray()
            .ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.All(hints.Keys, _ => Assert.True(true));

        var documented = new Dictionary<string, bool>();
        foreach (var line in File.ReadLines(Path.Combine(FindRepo(), "AGENTS.md")))
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^\|\s*`([a-z_]+)`\s*\|.*\|\s*(No|Yes)\b[^|]*\|\s*$");
            if (m.Success) documented[m.Groups[1].Value] = m.Groups[2].Value == "No";
        }

        Assert.True(documented.Count >= 50, $"the AGENTS.md table should list every tool, found {documented.Count}");
        Assert.Equal(hints.Keys.Order(), documented.Keys.Order());
        foreach (var (tool, readOnly) in documented)
            Assert.True(hints[tool] == readOnly, $"{tool}: AGENTS.md says changes the disk = {!readOnly}, readOnlyHint = {hints[tool]}");
        Assert.Equal(5, hints.Count(h => !h.Value));
    }

    [Fact]
    public void Results_carry_the_JSON_as_structured_content_from_protocol_2025_06_18_and_the_text_stays()
    {
        Call("initialize", new { protocolVersion = "2025-06-18" });
        var result = Tool("drive_map", new { root = _root, depth = "1" });

        var text = Text(result);
        var structured = result.GetProperty("structuredContent");
        Assert.Equal(JsonValueKind.Object, structured.ValueKind);
        Assert.Equal("devstorage.map/1", structured.GetProperty("schema").GetString());
        // The same document twice (the text keeps its indentation): an agent may read either.
        Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(text).RootElement, structured));
    }

    [Fact]
    public void An_older_client_gets_text_only()
    {
        var init = Call("initialize", new { protocolVersion = "2025-03-26" });
        Assert.Equal("2025-03-26", init.GetProperty("result").GetProperty("protocolVersion").GetString());

        var result = Tool("drive_map", new { root = _root, depth = "1" });
        Assert.Equal("devstorage.map/1", JsonDocument.Parse(Text(result)).RootElement.GetProperty("schema").GetString());
        Assert.False(result.TryGetProperty("structuredContent", out _));
    }

    [Fact]
    public void The_instructions_and_the_skill_file_name_only_tools_that_exist()
    {
        var init = Call("initialize", new { protocolVersion = "2025-06-18" }).GetProperty("result");
        var instructions = init.GetProperty("instructions").GetString()!;
        var tools = Call("tools/list").GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()!).ToHashSet();

        var skill = Path.Combine(FindRepo(), "agent-skill", "SKILL.md");
        foreach (var text in new[] { instructions, File.ReadAllText(skill) })
        {
            var named = System.Text.RegularExpressions.Regex.Matches(text, @"\b[a-z]+(?:_[a-z]+)+\b").Select(m => m.Value).ToHashSet();
            named.ExceptWith(["known_false"]);
            Assert.All(named, n => Assert.Contains(n, tools));
            Assert.Contains("can_it_come_back", named);
        }
        Assert.Contains("Never call the person's own files safe to delete", instructions);
    }

    private static string FindRepo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "agent-skill"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("agent-skill folder not found");
    }

    [Fact]
    public void An_agent_can_ask_what_can_come_back_and_what_a_folder_is_and_nothing_changes()
    {
        Call("initialize", new { protocolVersion = "2025-06-18" });
        var tools = Call("tools/list").GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()).ToList();
        foreach (var t in new[] { "can_it_come_back", "backup_status", "explain_folder", "why_filling", "phone_backups", "onedrive_space", "used_installers", "storage_sense" })
            Assert.Contains(t, tools);
        // The person's files stay as they were. The app's own data folder may gain the folder map it keeps for next time
        // (folders only, no file names), as AGENTS.md says.
        List<string> PersonsFiles() => Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(_data, StringComparison.OrdinalIgnoreCase)).Order().ToList();
        var before = PersonsFiles();

        var comeback = JsonDocument.Parse(Text(Tool("can_it_come_back", new { root = _root }))).RootElement;
        Assert.Equal("devstorage.comeback/1", comeback.GetProperty("schema").GetString());
        Assert.Equal(4, comeback.GetProperty("parts").GetArrayLength());
        var onlyHere = comeback.GetProperty("parts").EnumerateArray().Single(p => p.GetProperty("kind").GetString() == "OnlyHere");
        Assert.False(onlyHere.TryGetProperty("biggest", out _));   // the person's own folders: a total, never a list

        var explain = JsonDocument.Parse(Text(Tool("explain_folder", new { path = @"C:\Windows\WinSxS" }))).RootElement;
        Assert.Equal("LeaveAlone", explain.GetProperty("verdict").GetString());
        var unknown = JsonDocument.Parse(Text(Tool("explain_folder", new { path = _root }))).RootElement;
        Assert.False(unknown.GetProperty("known").GetBoolean());

        Assert.Equal(before, PersonsFiles());
    }

    [Fact]
    public void An_agent_can_map_a_folder_and_nothing_in_it_changes()
    {
        Call("initialize", new { protocolVersion = "2025-06-18" });
        var before = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().ToList();

        var map = JsonDocument.Parse(Text(Tool("drive_map", new { root = _root, depth = "1" }))).RootElement;

        Assert.Equal("devstorage.map/1", map.GetProperty("schema").GetString());
        Assert.False(map.GetProperty("modifiesDisk").GetBoolean());
        Assert.True(map.GetProperty("tree").GetProperty("bytes").GetInt64() > 0);
        Assert.Equal(before, Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories).Order().ToList());
    }

    [Fact]
    public void System_actions_are_planned_checked_and_refused_without_a_policy()
    {
        Call("initialize", new { protocolVersion = "2025-06-18", clientInfo = new { name = "test agent" } });

        // Nothing here touches the PC: a wrong request plans nothing, and an install is only planned.
        var wrong = JsonDocument.Parse(Text(Tool("plan_system_actions", new { actions = "startup-off:No such program,format-disk" }))).RootElement;
        Assert.Equal(2, wrong.GetProperty("problems").GetArrayLength());
        Assert.False(wrong.TryGetProperty("planId", out _));

        // Any package an agent names is refused; only one this app uninstalled can be put back.
        var anyPackage = JsonDocument.Parse(Text(Tool("plan_system_actions", new { actions = "npm-install:left-pad@1.3.0" }))).RootElement;
        Assert.Contains("only puts back a tool this app uninstalled", anyPackage.GetProperty("problems")[0].GetString());

        var runs0 = Path.Combine(_data, "actions", "runs");
        Directory.CreateDirectory(runs0);
        File.WriteAllText(Path.Combine(runs0, "0123456789abcdef0123456789abcdef.json"), """
            {"runId":"0123456789abcdef0123456789abcdef","planId":"p","utc":"2026-10-01T00:00:00Z","by":"test","reason":"",
             "steps":[{"kind":"npm-uninstall","target":"left-pad","bytes":1,"effect":"npm uninstall -g left-pad (version 1.3.0).","status":"Done","detail":"ok"}]}
            """);
        var plan = JsonDocument.Parse(Text(Tool("plan_system_actions", new { actions = "npm-install:left-pad@1.3.0" }))).RootElement;
        Assert.False(plan.GetProperty("unattendedAllowed").GetBoolean());
        var planId = plan.GetProperty("planId").GetString()!;

        var applied = Tool("apply_system_actions", new { plan_id = planId, reason = "test" });
        var all = string.Join(" ", applied.GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()));
        Assert.Contains("unattendedActions", all);
        Assert.Contains("sparewise actions apply " + planId, all);

        var runs = JsonDocument.Parse(Text(Tool("system_action_runs", new { }))).RootElement;
        Assert.Equal(1, runs.GetProperty("runs").GetArrayLength());   // only the seeded one: nothing was applied

        var status = JsonDocument.Parse(Text(Tool("machine_status", new { }))).RootElement;
        Assert.Equal("devstorage.status/1", status.GetProperty("schema").GetString());
        Assert.True(status.GetProperty("drive").GetProperty("freeBytes").GetInt64() > 0);
        Assert.Empty(status.GetProperty("policy").GetProperty("unattendedActions").EnumerateArray());
    }

    [Fact]
    public void An_agent_cannot_apply_without_a_policy_and_is_told_what_the_person_can_do()
    {
        Call("initialize", new { protocolVersion = "2025-06-18" });

        var plan = JsonDocument.Parse(Text(Tool("plan_free_space", new { free = "1KB", only = "npm-cache" }))).RootElement;
        foreach (var step in plan.GetProperty("steps").EnumerateArray())
            Assert.StartsWith(_root, step.GetProperty("path").GetString()!, StringComparison.OrdinalIgnoreCase);

        var planId = plan.GetProperty("planId").GetString()!;
        var applied = Tool("apply_plan", new { plan_id = planId });
        var all = string.Join(" ", applied.GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()));

        Assert.Contains("sparewise apply " + planId, all);
        Assert.True(Directory.Exists(_cache));
    }

    [Fact]
    public void With_a_policy_an_agent_can_apply_and_undo()
    {
        File.WriteAllText(Path.Combine(_data, "policy.json"), """{"allowUnattendedReversible": true}""");
        Call("initialize", new { protocolVersion = "2025-06-18" });

        var plan = JsonDocument.Parse(Text(Tool("plan_free_space", new { free = "1KB", only = "npm-cache" }))).RootElement;
        foreach (var step in plan.GetProperty("steps").EnumerateArray())
            Assert.StartsWith(_root, step.GetProperty("path").GetString()!, StringComparison.OrdinalIgnoreCase);

        var outcome = JsonDocument.Parse(Text(Tool("apply_plan", new { plan_id = plan.GetProperty("planId").GetString() }))).RootElement;
        Assert.True(outcome.GetProperty("applied").GetBoolean());
        Assert.False(Directory.Exists(_cache));

        Tool("undo_run", new { run_id = outcome.GetProperty("runId").GetString() });
        Assert.True(File.Exists(Path.Combine(_cache, "_cacache", "blob.bin")));
    }

    [Fact]
    public void Unknown_methods_and_tools_are_errors_not_crashes()
    {
        Assert.Equal(-32601, Call("does/not/exist").GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, Call("tools/call", new { name = "rm_rf", arguments = new { } }).GetProperty("error").GetProperty("code").GetInt32());
        Assert.NotNull(Call("ping").GetProperty("result").ValueKind.ToString());   // still alive
    }
}
