using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace JTeamsNotify.Companion;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly Icon _icon;
    private readonly NotifyIcon _notifyIcon;
    private readonly StartupRegistration _startupRegistration = new();
    private readonly ToolStripMenuItem _startupItem;
    private readonly WidgetApiServer _widgetApiServer;
    private readonly WidgetPairingKey _pairingKey;

    public TrayApplicationContext(WidgetApiServer widgetApiServer, WidgetPairingKey pairingKey)
    {
        _widgetApiServer = widgetApiServer;
        _pairingKey = pairingKey;
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        var displayVersion = version is null
            ? "unknown"
            : $"{version.Major}.{version.Minor}.{version.Build}";

        using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "JTeamsNotify.Companion.resources.app.ico")
            ?? throw new InvalidOperationException("The companion icon resource is missing.");
        _icon = new Icon(iconStream);

        var versionItem = new ToolStripMenuItem($"JTeamsNotify v{displayVersion}")
        {
            Enabled = false,
        };
        _startupItem = new ToolStripMenuItem("Start with Windows")
        {
            Checked = _startupRegistration.IsEnabled,
        };
        _startupItem.Click += StartupItem_Click;

        var copyKeyItem = new ToolStripMenuItem("Copy widget pairing key");
        copyKeyItem.Click += (_, _) => CopyPairingKey();
        var regenerateKeyItem = new ToolStripMenuItem("Regenerate widget pairing key");
        regenerateKeyItem.Click += (_, _) => RegeneratePairingKey();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitThread();

        var menu = new ContextMenuStrip();
        menu.Items.Add(versionItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startupItem);
        menu.Items.Add(copyKeyItem);
        menu.Items.Add(regenerateKeyItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = _icon,
            Text = $"JTeamsNotify v{displayVersion} - Monitoring Teams",
            Visible = true,
        };
    }

    protected override void ExitThreadCore()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
        base.ExitThreadCore();
    }

    private void StartupItem_Click(object? sender, EventArgs e)
    {
        try
        {
            var enabled = !_startupRegistration.IsEnabled;
            _startupRegistration.SetEnabled(enabled);
            _startupItem.Checked = enabled;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.Message,
                "Unable to update startup setting",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void CopyPairingKey()
    {
        try
        {
            Clipboard.SetText(_widgetApiServer.PairingKey);
            MessageBox.Show(
                "Paste the key into the widget's Pairing key setting in iCUE. "
                + "Treat it as a password. Clear your clipboard and clipboard history afterwards.",
                "Widget pairing key copied",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(ex.Message, "Unable to copy pairing key",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RegeneratePairingKey()
    {
        if (MessageBox.Show(
            "Invalidate the old key and disconnect all widgets? "
            + "You will need to copy the new key into each widget's iCUE settings.",
            "Regenerate widget pairing key",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _widgetApiServer.ReplacePairingKey(_pairingKey.Regenerate());
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Unable to regenerate pairing key",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        MessageBox.Show(
            "The old key has been revoked. Use Copy widget pairing key and update each widget in iCUE.",
            "Widget pairing key regenerated",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }
}