using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace DevStorage.Core.Analysis;

/// <summary>
/// "What might this folder be?" for a folder Sparewise does not know, asked of an AI model the person already runs
/// with Ollama on this PC. Nothing is downloaded and nothing leaves the PC: only the folder's name and the names of
/// what is directly inside it go to Ollama on localhost, never file contents. The answer is a guess, shown as one,
/// and never changes what Sparewise offers to clear: every verdict stays the tested rule.
/// </summary>
public static class LocalModelGuess
{
    public const string Endpoint = "http://127.0.0.1:11434";
    public const int MaxNames = 40;

    /// <summary>Replaceable for tests: sends a request to Ollama and returns the response body, or null.</summary>
    public static Func<HttpMethod, string, string?, CancellationToken, Task<string?>> Send { get; set; } = SendAsync;

    /// <summary>The first model Ollama has, or null when Ollama is not running or has none.</summary>
    public static async Task<string?> ModelAsync(CancellationToken ct = default)
    {
        var body = await Send(HttpMethod.Get, "/api/tags", null, ct);
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array
                ? models.EnumerateArray().Select(m => m.TryGetProperty("name", out var n) ? n.GetString() : null).FirstOrDefault(n => !string.IsNullOrEmpty(n))
                : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>One or two sentences from the local model, or null when it could not answer.</summary>
    public static async Task<string?> GuessAsync(string folder, string model, CancellationToken ct = default)
    {
        var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        var parent = Path.GetFileName(Path.GetDirectoryName(folder.TrimEnd('\\', '/')) ?? "");
        List<string> inside;
        try { inside = new DirectoryInfo(folder).EnumerateFileSystemInfos().Take(MaxNames).Select(e => e.Name).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { inside = []; }

        var prompt = "In one or two plain sentences, say what this Windows folder is most likely used for and which program made it. " +
                     "If you are not sure, say so. Do not say whether it can be deleted.\n" +
                     $"Folder: {name}\nInside the folder: {parent}\nIt contains: {string.Join(", ", inside)}";
        var request = new MemoryStream();
        using (var w = new Utf8JsonWriter(request))
        {
            w.WriteStartObject();
            w.WriteString("model", model);
            w.WriteString("prompt", prompt);
            w.WriteBoolean("stream", false);
            w.WriteStartObject("options");
            w.WriteNumber("num_predict", 120);
            w.WriteNumber("temperature", 0.2);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        var body = await Send(HttpMethod.Post, "/api/generate", Encoding.UTF8.GetString(request.ToArray()), ct);
        if (body is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement.TryGetProperty("response", out var r) ? r.GetString()?.Trim() : null;
            return string.IsNullOrEmpty(text) ? null : text.Length > 400 ? text[..400] + "…" : text;
        }
        catch (JsonException) { return null; }
    }

    // Localhost only: never through a corporate proxy (SystemProxy).
    private static readonly HttpClient Client = SystemProxy.LocalOnlyClient();
    static LocalModelGuess() { Client.BaseAddress = new Uri(Endpoint); Client.Timeout = TimeSpan.FromSeconds(60); }

    private static async Task<string?> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Asking whether Ollama is there must be quick; an answer may take longer.
            cts.CancelAfter(method == HttpMethod.Get ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(60));
            using var response = await Client.SendAsync(request, cts.Token);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(cts.Token) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException) { return null; }
    }
}
