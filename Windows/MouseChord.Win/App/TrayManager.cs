using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MouseChord.Win.App;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _autoMuteItem;
    private readonly ToolStripMenuItem _uuBridgeItem;

    public event Action? OpenSettingsRequested;
    public event Action? TogglePauseRequested;
    public event Action? ToggleAutoMuteRequested;
    public event Action? ToggleUuBridgeRequested;
    public event Action? QuitRequested;

    public TrayManager()
    {
        _statusItem = new ToolStripMenuItem("MouseChord · 运行中") { Enabled = false };
        var settingsItem = new ToolStripMenuItem("打开设置…", null, (_, _) => OpenSettingsRequested?.Invoke());
        _pauseItem = new ToolStripMenuItem("暂停接管", null, (_, _) => TogglePauseRequested?.Invoke());
        _autoMuteItem = new ToolStripMenuItem("录音时自动静音", null, (_, _) => ToggleAutoMuteRequested?.Invoke()) { CheckOnClick = false };
        _uuBridgeItem = new ToolStripMenuItem("UU 远程语音透传", null, (_, _) => ToggleUuBridgeRequested?.Invoke()) { CheckOnClick = false };
        var quitItem = new ToolStripMenuItem("退出 MouseChord", null, (_, _) => QuitRequested?.Invoke());

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_autoMuteItem);
        menu.Items.Add(_uuBridgeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(quitItem);

        _icon = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "MouseChord",
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                OpenSettingsRequested?.Invoke();
        };
    }

    public void UpdateState(bool visible, bool paused, bool autoMute, bool uuBridge, string summary)
    {
        _icon.Visible = visible;
        string tip = $"MouseChord · {summary}";
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;
        _statusItem.Text = $"MouseChord · {summary}";
        _pauseItem.Text = paused ? "恢复接管" : "暂停接管";
        _autoMuteItem.Checked = autoMute;
        _uuBridgeItem.Checked = uuBridge;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "MouseChord.ico");
            if (File.Exists(path))
                return new Icon(path);
        }
        catch { }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
