using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DevStorage.App;

/// <summary>
/// Big numbers count up to their value ("0.0 GB" to "434.1 GB") in half a second,
/// instead of appearing. Bind <c>CountUp.Text</c> instead of <c>Text</c>.
/// Off when Windows' animation effects are off, and screen readers always get
/// the final value at once.
/// </summary>
public static partial class CountUp
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(CountUp), new PropertyMetadata("", OnTextChanged));

    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);

    private static readonly DependencyProperty TimerProperty = DependencyProperty.RegisterAttached(
        "Timer", typeof(DispatcherTimer), typeof(CountUp));

    [GeneratedRegex(@"^(?<number>\d+(?:[.,]\d+)?)(?<rest>.*)$", RegexOptions.Singleline)]
    private static partial Regex NumberThenText();

    /// <summary>The text at a point in the count, for a value like "434.1 GB". Exposed for tests.</summary>
    public static string Frame(string target, double progress)
    {
        var m = NumberThenText().Match(target);
        if (!m.Success) return target;
        var raw = m.Groups["number"].Value;
        var separator = raw.Contains(',') ? "," : ".";
        var decimals = raw.Contains(separator) ? raw.Length - raw.IndexOf(separator, StringComparison.Ordinal) - 1 : 0;
        var value = double.Parse(raw.Replace(',', '.'), CultureInfo.InvariantCulture);
        var eased = 1 - Math.Pow(1 - Math.Clamp(progress, 0, 1), 3);   // fast start, gentle stop
        var shown = (value * eased).ToString("F" + decimals, CultureInfo.InvariantCulture).Replace(".", separator);
        return shown + m.Groups["rest"].Value;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        var target = e.NewValue as string ?? "";
        AutomationProperties.SetName(block, target);

        (block.GetValue(TimerProperty) as DispatcherTimer)?.Stop();
        if (!SystemParameters.ClientAreaAnimation || !NumberThenText().IsMatch(target))
        {
            block.Text = target;
            return;
        }

        var started = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Render, block.Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var progress = (DateTime.UtcNow - started).TotalMilliseconds / 550;
            block.Text = progress >= 1 ? target : Frame(target, progress);
            if (progress >= 1) timer.Stop();
        };
        block.SetValue(TimerProperty, timer);
        block.Text = Frame(target, 0);
        timer.Start();
    }
}
