using DevStorage.Core.Locations;

namespace DevStorage.Tests;

public sealed class PathResolverTests
{
    [WindowsFact]
    public void Expands_environment_tokens()
    {
        var resolver = new PathResolver(name => name switch
        {
            "UserProfile" => @"C:\Users\x",
            _ => null
        });

        Assert.Equal(@"C:\Users\x\.ollama\models", resolver.Resolve(@"%UserProfile%\.ollama\models"));
    }

    [UnixFact]
    public void Backslash_templates_resolve_to_forward_slash_paths_on_unix()
    {
        var resolver = new PathResolver(name => name == "HOME" ? "/home/x" : null);

        Assert.Equal("/home/x/.ollama/models", resolver.Resolve(@"%HOME%\.ollama\models"));
    }

    [Fact]
    public void Returns_null_when_a_variable_is_undefined()
    {
        var resolver = new PathResolver(_ => null);

        Assert.Null(resolver.Resolve(@"%NoSuchVariable%\models"));
    }

    [Fact]
    public void Returns_null_for_an_empty_template()
    {
        Assert.Null(new PathResolver().Resolve("   "));
    }

    [Fact]
    public void Every_known_location_template_is_well_formed()
    {
        var resolver = new PathResolver(_ => @"C:\fake");

        foreach (var location in EveryTable.Rows)
        {
            var resolved = resolver.Resolve(location.PathTemplate);
            Assert.False(string.IsNullOrWhiteSpace(resolved), $"{location.Id} failed to resolve.");
            Assert.DoesNotContain("%", resolved);
        }
    }
}
