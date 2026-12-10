using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Share Sparewise": tell a friend, by copying a short message with the link, or opening the share page of email,
/// WhatsApp, X, LinkedIn, Reddit or Facebook in the browser with that message filled in. The app itself sends
/// nothing: the person sees the message in the other service and decides whether to post it. After a clean-up the
/// message says how much was freed; it never holds a path, a file name or anything else from this PC.
/// </summary>
public partial class MainViewModel
{
    public const string ShareUrl = "https://sparewise.app";

    /// <summary>The message to share: what was freed when there is a result, otherwise what Sparewise does.</summary>
    public string ShareMessage => _resultClearedBytes > 0 && HasResultMessage
        ? Localizer.F("I freed {0} on my PC with Sparewise. It clears only what rebuilds itself, and nothing leaves the PC. Free:",
            LocationRowViewModel.FormatSize(_resultClearedBytes))
        : Localizer.T("Sparewise shows why your C: drive is full and offers to clear only what usually rebuilds itself. Free, no account, no ads:");

    /// <summary>The share page of each service, with the message and the link filled in. Null for an unknown one.</summary>
    public static string? ShareLink(string target, string message, string url)
    {
        var text = Uri.EscapeDataString(message + " " + url);
        var m = Uri.EscapeDataString(message);
        var u = Uri.EscapeDataString(url);
        return target switch
        {
            "email" => $"mailto:?subject={Uri.EscapeDataString("Sparewise")}&body={text}",
            "whatsapp" => $"https://wa.me/?text={text}",
            "x" => $"https://x.com/intent/post?text={m}&url={u}",
            "linkedin" => $"https://www.linkedin.com/sharing/share-offsite/?url={u}",
            "reddit" => $"https://www.reddit.com/submit?url={u}&title={m}",
            "facebook" => $"https://www.facebook.com/sharer/sharer.php?u={u}",
            _ => null,
        };
    }

    /// <summary>Replaceable for tests: opens a link in the browser or mail app.</summary>
    public Action<string> OpenLink { get; init; } = link =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true });

    /// <summary>The terms of use in plain words (as is, your choices, keep backups); the license is the full text.</summary>
    public const string TermsUrl = "https://sparewise.app/terms/";

    [RelayCommand]
    private void OpenTerms()
    {
        try { OpenLink(TermsUrl); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error("Could not open the terms page", ex);
            StatusText = Localizer.F("Could not open {0}", TermsUrl);
        }
    }

    [RelayCommand]
    private void ShareCopy()
    {
        _clipboard.SetText(ShareMessage + " " + ShareUrl);
        StatusText = Localizer.T("Copied. Paste it into a message to a friend.");
    }

    [RelayCommand]
    private void ShareVia(string? target)
    {
        if (target is null || ShareLink(target, ShareMessage, ShareUrl) is not { } link) return;
        try { OpenLink(link); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error("Could not open the share page", ex);
            StatusText = Localizer.T("Could not open it. Use Copy link instead.");
        }
    }
}
