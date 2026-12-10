using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;

namespace DevStorage.UiTests;

/// <summary>
/// Saves a screenshot of the window after a scan, for design review.
/// Opt-in via DEVSTORAGE_SCREENSHOT=&lt;path.png&gt;; changes nothing.
/// </summary>
public sealed class ScreenshotCapture
{
    [Fact]
    public void Capture_the_window_after_a_scan()
    {
        var target = Environment.GetEnvironmentVariable("DEVSTORAGE_SCREENSHOT");
        if (string.IsNullOrWhiteSpace(target)) return;

        // Coordinates must match the screen's scaling, or the capture is offset.
        SetProcessDpiAwarenessContext(new IntPtr(-4));   // per-monitor v2

        using var app = new AppFixture();
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true, TimeSpan.FromMinutes(6)));
        app.Find("ScanButton")!.AsButton().Invoke();
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("StatusText", TimeSpan.FromSeconds(1))?.Name.Contains("Found", StringComparison.Ordinal) == true,
            TimeSpan.FromMinutes(3)));
        // Screen capture needs the window on top; behind another app it would
        // capture that app instead.
        app.Window.SetForeground();
        app.Window.Focus();
        Thread.Sleep(1500);

        Capture.Element(app.Window).ToFile(target);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
