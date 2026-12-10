using System.Net;
using System.Net.Http;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core;

/// <summary>
/// Sparewise's few network calls (the update check and download through Velopack, nothing else
/// that leaves the PC) go through the system proxy: Windows' WinHTTP / Internet Options setting,
/// or HTTPS_PROXY in the environment, which is what .NET's default proxy already reads. What .NET
/// does not do by itself is sign in to an authenticating corporate proxy; this adds the signed-in
/// user's default credentials to it, so no setting is needed in Sparewise. Localhost calls (the
/// person's own Ollama) never use a proxy.
/// </summary>
public static class SystemProxy
{
    private static bool _applied;

    /// <summary>Sets the process-wide default once; safe to call from every entry point.</summary>
    public static void Apply()
    {
        if (_applied) return;
        _applied = true;
        try
        {
            var proxy = HttpClient.DefaultProxy;
            proxy.Credentials ??= CredentialCache.DefaultCredentials;
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException)
        {
            AppLog.Warn($"System proxy not applied: {ex.Message}");
        }
    }

    /// <summary>What the process will use, for the log and status: "system proxy, default credentials" or "no proxy for GitHub".</summary>
    public static string Describe(Uri destination)
    {
        try
        {
            var proxy = HttpClient.DefaultProxy;
            var via = proxy.GetProxy(destination);
            return via is null || proxy.IsBypassed(destination) ? "direct (no proxy for this address)" : $"through {via} with the signed-in user's credentials";
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or UriFormatException)
        {
            return "unknown: " + ex.Message;
        }
    }

    /// <summary>A client for the person's own local services (Ollama): never through a proxy.</summary>
    public static HttpClient LocalOnlyClient() => new(new HttpClientHandler { UseProxy = false });
}
