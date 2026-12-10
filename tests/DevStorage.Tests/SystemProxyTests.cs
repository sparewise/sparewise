using System.Net;
using System.Net.Http;
using DevStorage.Core;

namespace DevStorage.Tests;

/// <summary>Network calls use the system proxy with the signed-in user's credentials; local ones never use a proxy.</summary>
public sealed class SystemProxyTests
{
    [Fact]
    public void Apply_gives_the_default_proxy_the_users_credentials_and_can_be_called_twice()
    {
        SystemProxy.Apply();
        SystemProxy.Apply();

        Assert.NotNull(HttpClient.DefaultProxy.Credentials);
        Assert.Same(CredentialCache.DefaultCredentials, HttpClient.DefaultProxy.Credentials);
    }

    [Fact]
    public void Describe_says_direct_or_through_which_proxy()
    {
        var text = SystemProxy.Describe(new Uri("https://api.github.com/"));
        Assert.True(text.StartsWith("direct") || text.StartsWith("through") || text.StartsWith("unknown"), text);
    }

    [Fact]
    public void The_local_client_is_a_usable_client()
    {
        using var client = SystemProxy.LocalOnlyClient();
        client.BaseAddress = new Uri("http://localhost:11434");
        Assert.Equal("localhost", client.BaseAddress.Host);
    }
}
