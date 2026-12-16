using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MouseChord.Win.App;
using MouseChord.Win.Native;
using MouseChord.Win.UI;

namespace MouseChord.Win;

public partial class AppMain : System.Windows.Application
{
    private const string MutexName = "Local\\MouseChord.Win.SingleInstance.v1";
    private const string ShowMsgName = "MouseChord.Win.ShowSettings.v1";

    private Mutex? _singleInstanceMutex;
    private uint _showSettingsMsg;
    private SystemEventWindow? _sysWindow;
    private Controller? _controller;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Optional offscreen render mode for automated visual QA of SettingsWindow & VoiceBridgeForm
        int renderIdx = Array.IndexOf(e.Args, "--render-settings");
        if (renderIdx >= 0 && renderIdx + 1 < e.Args.Length)
        {
            RenderSettingsOffscreen(e.Args[renderIdx + 1]);
            Shutdown(0);
            return;
        }
        int bridgeIdx = Array.IndexOf(e.Args, "--render-bridge");
        if (bridgeIdx >= 0 && bridgeIdx + 1 < e.Args.Length)
        {
            RenderBridgePreview(e.Args[bridgeIdx + 1]);
            Shutdown(0);
            return;
        }

        _showSettingsMsg = Win32.RegisterWindowMessage(ShowMsgName);
        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Broadcast to existing running instance to open its Settings window (works even if tray icon is hidden!)
            Win32.PostMessage(new IntPtr(0xFFFF), _showSettingsMsg, IntPtr.Zero, IntPtr.Zero);
            Shutdown(0);
            return;
        }

        _controller = new Controller(Dispatcher);
        _controller.OpenSettingsRequested += ShowSettings;
        _controller.QuitRequested += () => Shutdown(0);

        _sysWindow = new SystemEventWindow(_showSettingsMsg, ShowSettings, () => _controller.HandleSystemSleepOrLock());

        if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
            ShowSettings();
    }

    private void ShowSettings()
    {
        if (_controller is null) return;
        if (_settingsWindow is null)
            _settingsWindow = new SettingsWindow(_controller);

        _settingsWindow.SyncFromController();
        if (!_settingsWindow.IsVisible)
            _settingsWindow.Show();
        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
        var hwnd = new WindowInteropHelper(_settingsWindow).Handle;
        if (hwnd != IntPtr.Zero)
            Win32.ForceForeground(hwnd);
    }

    private void RenderSettingsOffscreen(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        using var ctrl = new Controller(Dispatcher);
        var win = new SettingsWindow(ctrl)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000
        };
        win.Show();
        for (int i = 0; i < 4; i++)
        {
            win.SelectPage(i);
            win.UpdateLayout();
            Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);

            int w = Math.Max(1, (int)Math.Ceiling(win.ActualWidth * 1.5));
            int h = Math.Max(1, (int)Math.Ceiling(win.ActualHeight * 1.5));
            var rtb = new RenderTargetBitmap(w, h, 144, 144, PixelFormats.Pbgra32);
            if (win.Content is Visual visual)
                rtb.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(outputDir, $"win_page{i}.png"));
            encoder.Save(fs);
        }
        win.DisposeBindings();
        win.Hide();
    }

    private static void RenderBridgePreview(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        using var form = new VoiceBridgeForm();
        form.PreparePreview("MacMini M5Pro", "就像这样，宽敞浅色半透明，稳稳浮在微信绿色麦克风上方，完全不遮挡。", Core.BridgeStyle.LightGlass, 1.75f);
        form.Location = new System.Drawing.Point(-20000, -20000);
        form.Show();
        form.Refresh();
        // Keep focus off TextBox during preview capture so WinForms doesn't highlight all text in blue
        form.ActiveControl = null;
        form.Refresh();
        using var bmp = new System.Drawing.Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
        bmp.Save(Path.Combine(outputDir, "bridge_light.png"), System.Drawing.Imaging.ImageFormat.Png);
        form.Hide();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _settingsWindow?.DisposeBindings();
        _sysWindow?.Dispose();
        _controller?.Dispose();
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }
        base.OnExit(e);
    }

    private sealed class SystemEventWindow : NativeWindow, IDisposable
    {
        private readonly uint _showMsg;
        private readonly Action _onShow;
        private readonly Action _onSleepOrLock;

        public SystemEventWindow(uint showMsg, Action onShow, Action onSleepOrLock)
        {
            _showMsg = showMsg;
            _onShow = onShow;
            _onSleepOrLock = onSleepOrLock;
            CreateHandle(new CreateParams { Caption = "MouseChord.SystemEventWindow" });
            Win32.WTSRegisterSessionNotification(Handle, Win32.NOTIFY_FOR_THIS_SESSION);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == _showMsg)
            {
                _onShow();
                return;
            }
            if (m.Msg == Win32.WM_WTSSESSION_CHANGE && m.WParam.ToInt32() == Win32.WTS_SESSION_LOCK)
            {
                _onSleepOrLock();
            }
            else if (m.Msg == Win32.WM_POWERBROADCAST && m.WParam.ToInt32() == Win32.PBT_APMSUSPEND)
            {
                _onSleepOrLock();
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                Win32.WTSUnRegisterSessionNotification(Handle);
                DestroyHandle();
            }
        }
    }
}
