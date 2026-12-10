using System.Windows;

namespace DevStorage.App;

/// <summary>
/// Seam over the system clipboard so the view models can be tested without a
/// live WPF clipboard, which is unavailable and flaky in a test runner.
/// </summary>
public interface IClipboard
{
    void SetText(string text);
}

public sealed class SystemClipboard : IClipboard
{
    public void SetText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception)
        {
            // The clipboard can be locked by another process. Losing a copy is
            // an annoyance; crashing over it is not acceptable.
        }
    }
}
