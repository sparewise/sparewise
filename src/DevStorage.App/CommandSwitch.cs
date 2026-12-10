using Wpf.Ui.Controls;

namespace DevStorage.App;

/// <summary>
/// A switch whose command runs however it is flipped. WPF runs a toggle button's command only
/// on a click; a screen reader or automation tool flips it through the toggle pattern, which
/// changed the switch on screen and did nothing else. Here that path runs the command too.
/// </summary>
public sealed class CommandSwitch : ToggleSwitch
{
    private bool _clicking;

    public CommandSwitch() => SetResourceReference(StyleProperty, typeof(ToggleSwitch));

    protected override void OnClick()
    {
        _clicking = true;
        try { base.OnClick(); }   // toggles, then runs the command
        finally { _clicking = false; }
    }

    protected override void OnToggle()
    {
        base.OnToggle();
        if (!_clicking && Command is { } command && command.CanExecute(CommandParameter))
            command.Execute(CommandParameter);
    }
}
