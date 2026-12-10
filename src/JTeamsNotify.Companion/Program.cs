using System.Windows.Forms;

namespace JTeamsNotify.Companion;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        using var accessibilityMonitor = new AccessibilityMonitor();
        using var activityTracker = new TeamsActivityTracker(accessibilityMonitor);
        try
        {
            var pairingKey = new WidgetPairingKey();
            using var widgetApiServer = new WidgetApiServer(activityTracker, pairingKey.LoadOrCreate());
            accessibilityMonitor.Start();
            widgetApiServer.Start();
            Application.Run(new TrayApplicationContext(widgetApiServer, pairingKey));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "JTeamsNotify failed to start",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}