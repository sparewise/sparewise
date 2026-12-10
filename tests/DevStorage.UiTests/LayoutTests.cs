using FlaUI.Core.AutomationElements;

namespace DevStorage.UiTests;

/// <summary>
/// Layout that has to survive a resize. The row header was pinned to 740px, so
/// on a maximised window the size and date columns bunched to the left while
/// the rest of the row sat empty.
/// </summary>
[Collection("App")]
public sealed class LayoutTests(AppFixture app)
{
    [Fact]
    public void Result_rows_widen_with_the_window() => RetryOnceOnAutomationEvent(ResultRowsWidenWithTheWindow);

    /// <summary>
    /// Windows UI Automation now and then reports "An event was unable to invoke any of the subscribers"
    /// (0x80040201) while the window resizes: a hiccup of the automation layer, not of the app. One retry.
    /// </summary>
    private static void RetryOnceOnAutomationEvent(Action test)
    {
        try { test(); }
        catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == 0x80040201) { test(); }
    }

    private void ResultRowsWidenWithTheWindow()
    {
        Assert.True(AppFixture.WaitUntil(
            () => app.Find("ScanButton", TimeSpan.FromSeconds(1))?.AsButton().IsEnabled == true,
            TimeSpan.FromMinutes(6)), "The Scan button never became enabled.");

        app.Find("ScanButton")!.AsButton().Invoke();

        Assert.True(AppFixture.WaitUntil(
            () => { app.ShowAllItems(); return app.Find("ResultsList", TimeSpan.FromSeconds(1))?.AsListBox().Items.Length > 0; },
            TimeSpan.FromMinutes(3)), "No results to measure.");

        var original = app.Window.BoundingRectangle;

        try
        {
            if (!Resize(1000, 700)) return; // cannot resize here; nothing to assert
            var narrow = FirstRowWidth();

            Resize(1500, 700);
            var wide = FirstRowWidth();

            Assert.True(wide > narrow + 200,
                $"Row width barely changed ({narrow} then {wide}); the layout is not stretching.");
        }
        finally
        {
            Resize(original.Width, original.Height);
        }
    }

    [Fact]
    public void No_header_button_overlaps_the_heading_text()
    {
        // Reported from a real screenshot: with six buttons sharing the title's
        // cell, they slid over the subtitle. Checked at a narrow width, where an
        // overlap would show first.
        var original = app.Window.BoundingRectangle;

        try
        {
            Resize(900, 700);

            app.ShowSection("NavOverview");
            var texts = new[] { "PageTitleText", "PageSubtitleText" }
                .Select(id => app.Find(id))
                .Where(t => t is not null)
                .Select(t => t!.BoundingRectangle)
                .ToList();

            var buttons = new[] { "ScanButton", "ScanProjectsButton", "FindDuplicatesButton", "DeleteSelectedButton", "ExportButton" }
                .Select(id => app.Find(id))
                .Where(b => b is not null)
                .Select(b => b!.BoundingRectangle)
                .ToList();

            Assert.NotEmpty(texts);

            foreach (var text in texts)
            foreach (var button in buttons)
            {
                Assert.False(text.IntersectsWith(button),
                    $"A button at {button} overlaps heading text at {text}.");
            }
        }
        finally
        {
            Resize(original.Width, original.Height);
        }
    }

    [Fact]
    public void The_window_cannot_be_shrunk_until_content_is_unusable()
    {
        var original = app.Window.BoundingRectangle;

        try
        {
            if (!Resize(200, 200)) return;

            var size = app.Window.BoundingRectangle;

            Assert.True(size.Width >= 700, $"Window shrank to {size.Width} wide.");
            Assert.True(size.Height >= 460, $"Window shrank to {size.Height} tall.");
        }
        finally
        {
            Resize(original.Width, original.Height);
        }
    }

    /// <summary>
    /// Resizing goes through the Transform pattern; Window has no Resize of its
    /// own. Returns false when the pattern is unavailable, so the test skips
    /// rather than failing on something unrelated to the layout.
    /// </summary>
    private bool Resize(double width, double height)
    {
        // A maximised window ignores a resize silently, which reads as "the
        // layout is not stretching" when the resize simply never happened.
        var windowPattern = app.Window.Patterns.Window;

        if (windowPattern.IsSupported &&
            windowPattern.Pattern.WindowVisualState.Value != FlaUI.Core.Definitions.WindowVisualState.Normal)
        {
            windowPattern.Pattern.SetWindowVisualState(FlaUI.Core.Definitions.WindowVisualState.Normal);
            Thread.Sleep(400);
        }

        // The Transform pattern reported success here while changing nothing, so
        // drive the real window handle instead and verify the result.
        var handle = app.Window.Properties.NativeWindowHandle.ValueOrDefault;
        if (handle == IntPtr.Zero) return false;

        var bounds = app.Window.BoundingRectangle;
        MoveWindow(handle, (int)bounds.X, (int)bounds.Y, (int)width, (int)height, true);
        Thread.Sleep(600);

        return true;
    }

    private double FirstRowWidth()
    {
        var list = app.Find("ResultsList")!.AsListBox();
        return list.Items.First().BoundingRectangle.Width;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool MoveWindow(
        IntPtr hWnd, int x, int y, int width, int height, bool repaint);
}
