using System.Text.Json.Nodes;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>Connecting AI assistants by editing their settings files: generated files only.</summary>
public sealed class AssistantConnectTests
{
    private const string Cli = @"C:\Apps\Sparewise\sparewise.exe";

    private static (Assistant Claude, Assistant Cursor, Assistant VsCode) In(SandboxDirectory s)
    {
        var known = AssistantConnect.Known(Path.Combine(s.Root, "Roaming"), Path.Combine(s.Root, "Profile"));
        return (known[0], known[1], known[2]);
    }

    [Fact]
    public void Claude_from_the_Microsoft_Store_uses_its_packaged_settings_folder()
    {
        using var s = new SandboxDirectory();
        var packaged = Path.Combine(s.Root, "Local", "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude");
        Assert.Equal(Path.Combine(s.Root, "Roaming", "Claude", "claude_desktop_config.json"), In(s).Claude.ConfigPath);

        Directory.CreateDirectory(packaged);
        var (claude, _, _) = In(s);

        Assert.Equal(Path.Combine(packaged, "claude_desktop_config.json"), claude.ConfigPath);
        Assert.Null(AssistantConnect.Connect(claude, Cli));
        Assert.Equal(AssistantState.Connected, AssistantConnect.StateOf(claude));
    }

    [Fact]
    public void An_assistant_that_is_not_installed_is_left_alone()
    {
        using var s = new SandboxDirectory();
        var (claude, _, _) = In(s);

        Assert.Equal(AssistantState.NotInstalled, AssistantConnect.StateOf(claude));
        Assert.Equal("not installed", AssistantConnect.Connect(claude, Cli));
        Assert.False(File.Exists(claude.ConfigPath));
    }

    [Fact]
    public void Connecting_adds_one_entry_keeps_everything_else_and_backs_up_the_original()
    {
        using var s = new SandboxDirectory();
        var (claude, _, _) = In(s);
        Directory.CreateDirectory(Path.GetDirectoryName(claude.ConfigPath)!);
        File.WriteAllText(claude.ConfigPath, """{ "theme": "dark", "mcpServers": { "other": { "command": "x.exe" } } }""");

        Assert.Equal(AssistantState.NotConnected, AssistantConnect.StateOf(claude));
        Assert.Null(AssistantConnect.Connect(claude, Cli));

        var root = JsonNode.Parse(File.ReadAllText(claude.ConfigPath))!;
        Assert.Equal("dark", root["theme"]!.GetValue<string>());
        Assert.Equal("x.exe", root["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal(Cli, root["mcpServers"]!["sparewise"]!["command"]!.GetValue<string>());
        Assert.Equal("mcp", root["mcpServers"]!["sparewise"]!["args"]![0]!.GetValue<string>());
        Assert.Contains("\"theme\": \"dark\"", File.ReadAllText(claude.ConfigPath + ".devstorage-backup").Replace("\"theme\":\"dark\"", "\"theme\": \"dark\""));
        Assert.Equal(AssistantState.Connected, AssistantConnect.StateOf(claude));

        Assert.Null(AssistantConnect.Disconnect(claude));
        var after = JsonNode.Parse(File.ReadAllText(claude.ConfigPath))!;
        Assert.False(after["mcpServers"]!.AsObject().ContainsKey("sparewise"));
        Assert.Equal("x.exe", after["mcpServers"]!["other"]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void VS_Code_gets_its_own_format_and_a_new_file_when_there_is_none()
    {
        using var s = new SandboxDirectory();
        var (_, _, vscode) = In(s);
        Directory.CreateDirectory(Path.GetDirectoryName(vscode.ConfigPath)!);

        Assert.Null(AssistantConnect.Connect(vscode, Cli));

        var entry = JsonNode.Parse(File.ReadAllText(vscode.ConfigPath))!["servers"]!["sparewise"]!;
        Assert.Equal("stdio", entry["type"]!.GetValue<string>());
        Assert.Equal(Cli, entry["command"]!.GetValue<string>());
        Assert.False(File.Exists(vscode.ConfigPath + ".devstorage-backup"));   // nothing existed to back up
    }

    [Fact]
    public void A_settings_file_it_cannot_read_or_with_a_strange_shape_is_never_changed()
    {
        using var s = new SandboxDirectory();
        var (_, cursor, _) = In(s);
        Directory.CreateDirectory(Path.GetDirectoryName(cursor.ConfigPath)!);
        File.WriteAllText(cursor.ConfigPath, "{ not json");

        Assert.Equal(AssistantState.Unreadable, AssistantConnect.StateOf(cursor));
        Assert.NotNull(AssistantConnect.Connect(cursor, Cli));
        Assert.Equal("{ not json", File.ReadAllText(cursor.ConfigPath));

        File.WriteAllText(cursor.ConfigPath, """{ "mcpServers": ["unexpected"] }""");
        Assert.NotNull(AssistantConnect.Connect(cursor, Cli));
        Assert.Equal("""{ "mcpServers": ["unexpected"] }""", File.ReadAllText(cursor.ConfigPath));
    }

    [Fact]
    public void Claude_Code_gets_a_command_to_run()
    {
        Assert.Equal("claude mcp add --scope user sparewise -- \"C:\\Apps\\Sparewise\\sparewise.exe\" mcp", AssistantConnect.ClaudeCodeCommand(Cli));
        Assert.Equal("codex mcp add sparewise -- \"C:\\Apps\\Sparewise\\sparewise.exe\" mcp", AssistantConnect.CodexCommand(Cli));
    }
}
