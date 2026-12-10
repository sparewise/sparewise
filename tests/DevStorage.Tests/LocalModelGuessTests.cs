using System.Net.Http;
using DevStorage.Core.Analysis;
using Xunit;

namespace DevStorage.Tests;

[Collection("LocalModel")]
public sealed class LocalModelGuessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "guess-" + Guid.NewGuid().ToString("N"));
    private readonly Func<HttpMethod, string, string?, CancellationToken, Task<string?>> _original = LocalModelGuess.Send;

    public void Dispose()
    {
        LocalModelGuess.Send = _original;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public async Task Asks_the_local_model_with_names_only_and_returns_its_words()
    {
        var folder = Path.Combine(_root, "Tools", "FooCache");
        Directory.CreateDirectory(Path.Combine(folder, "blobs"));
        File.WriteAllText(Path.Combine(folder, "index.db"), "secret content that must never be sent");
        string? sent = null;
        LocalModelGuess.Send = (method, path, json, _) =>
        {
            if (path == "/api/tags") return Task.FromResult<string?>("{\"models\":[{\"name\":\"llama3.2:3b\"}]}");
            sent = json;
            return Task.FromResult<string?>("{\"response\":\" Probably a cache made by the Foo tool. \"}");
        };

        var model = await LocalModelGuess.ModelAsync();
        var answer = await LocalModelGuess.GuessAsync(folder, model!);

        Assert.Equal("llama3.2:3b", model);
        Assert.Equal("Probably a cache made by the Foo tool.", answer);
        Assert.Contains("FooCache", sent);
        Assert.Contains("index.db", sent);
        Assert.DoesNotContain("secret content", sent);
    }

    [Fact]
    public async Task No_Ollama_means_no_model_and_no_guess()
    {
        LocalModelGuess.Send = (_, _, _, _) => Task.FromResult<string?>(null);
        Assert.Null(await LocalModelGuess.ModelAsync());
        Assert.Null(await LocalModelGuess.GuessAsync(_root, "any"));
    }

    [Fact]
    public void The_only_address_is_this_PC()
    {
        Assert.True(new Uri(LocalModelGuess.Endpoint).IsLoopback);
        var source = File.ReadAllText(Path.Combine(Repo(), "src", "DevStorage.Core", "Analysis", "LocalModelGuess.cs"));
        // No other address may appear in the file: every request goes to Endpoint.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, "https?://"));
    }

    private static string Repo()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "DevStorage.Core"))) d = d.Parent;
        return d!.FullName;
    }
}
