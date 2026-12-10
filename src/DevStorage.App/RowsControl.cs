using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace DevStorage.App;

/// <summary>
/// A list of rows whose buttons and switches a screen reader (and an automation tool) can reach.
/// A plain ItemsControl showed each row only as a data item named after the row, with the
/// buttons inside it hidden, so "Uninstall openclaw" could not be found or pressed without a mouse.
/// This one exposes the rows' own controls, the way a StackPanel of them would.
/// </summary>
public sealed class RowsControl : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
