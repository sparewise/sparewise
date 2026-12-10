using Velopack;

namespace DevStorage.App;

/// <summary>
/// The entry point. Velopack's install, update and uninstall steps run here, before WPF starts: the installer
/// re-runs this executable with a hook argument and kills it after 30 seconds. Handled in App.OnStartup, the hook
/// waited for WPF and the theme resources to load first, which on a slow PC (a VM just resumed) passed 30 seconds
/// and the installer reported "Install Partially Succeeded". Here the hook answers at once and exits.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Uninstalling also removes the "start when I sign in" entry, which would otherwise point at nothing.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ =>
            {
                new RunKeyStartupRegistration().Set(false);
                new ExplorerMenu().Set(false);
                // Set-aside items go back where they were (or to the Recycle Bin), never left in Sparewise's folder.
                try { new DevStorage.Core.Cleanup.UndoWindow(DevStorage.Core.Cleanup.UndoWindow.DefaultRoot).EmptyForUninstall(); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            })
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
