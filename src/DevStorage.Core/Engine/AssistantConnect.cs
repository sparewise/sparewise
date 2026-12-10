using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevStorage.Core.Engine;

/// <summary>An AI assistant this app can add itself to, and where that assistant keeps its MCP servers.</summary>
public sealed record Assistant(string Id, string Name, string ConfigPath, string SectionKey, bool NeedsTypeField);

public enum AssistantState { NotInstalled, NotConnected, Connected, Unreadable }

/// <summary>
/// One click to let an AI assistant use this app (as an MCP server), instead of
/// typing a command. Each assistant keeps its MCP servers in its own settings
/// file; connecting adds one entry named "sparewise" there and changes
/// nothing else. Before any change the original is copied next to it
/// (.devstorage-backup), a file that cannot be read is left alone, and
/// disconnecting removes only this entry. Agents still get only what the policy
/// file allows: read and plan freely, change nothing without it.
/// </summary>
public static class AssistantConnect
{
    public const string EntryName = "sparewise";

    /// <summary>The assistants on Windows whose settings file format is documented.</summary>
    public static IReadOnlyList<Assistant> Known(string appData, string userProfile) =>
    [
        new("claude", "Claude", ClaudeConfig(appData), "mcpServers", false),
        new("cursor", "Cursor", Path.Combine(userProfile, ".cursor", "mcp.json"), "mcpServers", false),
        new("vscode", "VS Code (GitHub Copilot)", Path.Combine(appData, "Code", "User", "mcp.json"), "servers", true)
    ];

    /// <summary>
    /// Claude from the Microsoft Store runs packaged: Windows keeps its settings under
    /// LocalAppData\Packages\Claude_*\LocalCache\Roaming\Claude and the app never reads
    /// the plain AppData copy. Use the packaged folder when it exists.
    /// </summary>
    internal static string ClaudeConfig(string appData)
    {
        var plain = Path.Combine(appData, "Claude", "claude_desktop_config.json");
        var local = Path.Combine(Path.GetDirectoryName(appData) ?? appData, "Local", "Packages");
        try
        {
            if (Directory.Exists(local))
                foreach (var pkg in Directory.EnumerateDirectories(local, "Claude_*"))
                {
                    var dir = Path.Combine(pkg, "LocalCache", "Roaming", "Claude");
                    if (Directory.Exists(dir)) return Path.Combine(dir, "claude_desktop_config.json");
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return plain;
    }

    public static IReadOnlyList<Assistant> Known() => Known(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>The command Claude Code uses to add a server, for the person to run.</summary>
    /// <summary>
    /// The command Codex uses to add a server. Codex (its CLI, and the Codex tab in the ChatGPT desktop app)
    /// runs local servers; ChatGPT's ordinary chat only reaches remote ones, so it cannot use Sparewise.
    /// </summary>
    public static string CodexCommand(string cliPath) => $"codex mcp add {EntryName} -- \"{cliPath}\" mcp";

    public static string ClaudeCodeCommand(string cliPath) => $"claude mcp add --scope user {EntryName} -- \"{cliPath}\" mcp";

    public static AssistantState StateOf(Assistant a)
    {
        // The assistant's own folder is how we know it is installed.
        if (!Directory.Exists(Path.GetDirectoryName(a.ConfigPath))) return AssistantState.NotInstalled;
        if (!File.Exists(a.ConfigPath)) return AssistantState.NotConnected;
        var root = Read(a.ConfigPath);
        if (root is null) return AssistantState.Unreadable;
        return root[a.SectionKey] is JsonObject servers && servers.ContainsKey(EntryName) ? AssistantState.Connected : AssistantState.NotConnected;
    }

    /// <summary>What the entry will be, shown to the person before it is written.</summary>
    public static JsonObject EntryFor(Assistant a, string cliPath)
    {
        var entry = new JsonObject();
        if (a.NeedsTypeField) entry["type"] = "stdio";
        entry["command"] = cliPath;
        entry["args"] = new JsonArray("mcp");
        return entry;
    }

    /// <summary>Adds the entry, keeping everything else. Returns null, or why nothing was changed.</summary>
    public static string? Connect(Assistant a, string cliPath)
    {
        if (!Directory.Exists(Path.GetDirectoryName(a.ConfigPath))) return "not installed";
        JsonObject root;
        if (File.Exists(a.ConfigPath))
        {
            if (Read(a.ConfigPath) is not { } existing) return "its settings file could not be read, so it was left alone";
            root = existing;
            File.Copy(a.ConfigPath, a.ConfigPath + ".devstorage-backup", overwrite: true);
        }
        else
        {
            root = new JsonObject();
        }

        if (root[a.SectionKey] is not JsonObject servers)
        {
            if (root[a.SectionKey] is not null) return "its settings file has an unexpected shape, so it was left alone";
            servers = new JsonObject();
            root[a.SectionKey] = servers;
        }
        servers[EntryName] = EntryFor(a, cliPath);
        Write(a.ConfigPath, root);
        return null;
    }

    /// <summary>Removes only this app's entry. Returns null, or why nothing was changed.</summary>
    public static string? Disconnect(Assistant a)
    {
        if (!File.Exists(a.ConfigPath)) return null;
        if (Read(a.ConfigPath) is not { } root) return "its settings file could not be read, so it was left alone";
        if (root[a.SectionKey] is not JsonObject servers || !servers.ContainsKey(EntryName)) return null;
        File.Copy(a.ConfigPath, a.ConfigPath + ".devstorage-backup", overwrite: true);
        servers.Remove(EntryName);
        Write(a.ConfigPath, root);
        return null;
    }

    private static JsonObject? Read(string path)
    {
        try
        {
            // Another app's file: read without touching its access time, like every read in this tool.
            string text;
            using (var stream = Scanning.AccessTimePreservingFile.OpenRead(path))
            using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Write(string path, JsonObject root) =>
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}
