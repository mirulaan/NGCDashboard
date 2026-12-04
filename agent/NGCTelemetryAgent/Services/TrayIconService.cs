using System.Drawing;
using System.Windows.Forms;
using NGCTelemetryAgent.Models;

namespace NGCTelemetryAgent.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _backupItem;

    public event Action? OpenConsoleRequested;
    public event Action? ForcePushRequested;
    public event Action? RunBackupRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? ExitRequested;

    public TrayIconService(AgentConfig config)
    {
        _notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = $"NGC Telemetry Agent v{AgentInfo.CurrentAssemblyVersion}",
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenConsoleRequested?.Invoke();

        var menu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem("Open Monitoring Console", null, (_, _) => OpenConsoleRequested?.Invoke())
        {
            Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold)
        };
        var titleItem = new ToolStripMenuItem($"NGC Telemetry Agent v{AgentInfo.CurrentAssemblyVersion}")
        {
            Enabled = false
        };

        _statusItem = new ToolStripMenuItem("Telemetry: Initializing...");
        var scheduleDisplay = TimeSpan.TryParse(config.BackupScheduleTime, out var ts)
            ? DateTime.Today.Add(ts).ToString("h:mm tt")
            : config.BackupScheduleTime;
        _backupItem = new ToolStripMenuItem($"Backup: Scheduled ({scheduleDisplay})");

        var pushItem = new ToolStripMenuItem("Force Telemetry Push", null, (_, _) => ForcePushRequested?.Invoke());
        var backupNowItem = new ToolStripMenuItem("Run Daily Backup Now", null, (_, _) => RunBackupRequested?.Invoke());
        var checkUpdateItem = new ToolStripMenuItem("Check for Updates", null, (_, _) => CheckUpdatesRequested?.Invoke());
        var exitItem = new ToolStripMenuItem("Exit Agent", null, (_, _) => ExitRequested?.Invoke());

        menu.Items.Add(openItem);
        menu.Items.Add(titleItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_statusItem);
        menu.Items.Add(_backupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(pushItem);
        menu.Items.Add(backupNowItem);
        menu.Items.Add(checkUpdateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = menu;
    }

    public void UpdateTelemetryStatus(string text)
    {
        _statusItem.Text = text;
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void UpdateBackupStatus(string text)
    {
        _backupItem.Text = text;
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        _notifyIcon.ShowBalloonTip(2500, title, message, icon);
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
