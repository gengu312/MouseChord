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
        using var win = new VoiceBridgeForm();
        win.Left = -20000;
        win.Top = -20000;
        win.Show();

        void SaveVisual(FrameworkElement root, FrameworkElement capsule, string filePath, bool darkBackdrop)
        {
            const double dpi = 168.0; // 175% HiDPI
            const double pad = 32.0;
            double scale = dpi / 96.0;
            var prevBg = ((System.Windows.Controls.Panel)root).Background;
            ((System.Windows.Controls.Panel)root).Background = new SolidColorBrush(darkBackdrop
                ? System.Windows.Media.Color.FromRgb(235, 240, 246)
                : System.Windows.Media.Color.FromRgb(242, 245, 250));
            root.UpdateLayout();

            int fullW = (int)Math.Ceiling(root.ActualWidth * scale);
            int fullH = (int)Math.Ceiling(root.ActualHeight * scale);
            var rtb = new RenderTargetBitmap(fullW, fullH, dpi, dpi, PixelFormats.Pbgra32);
            rtb.Render(root);
            ((System.Windows.Controls.Panel)root).Background = prevBg;

            var pos = capsule.TransformToAncestor(root).Transform(new System.Windows.Point(0, 0));
            int cx = Math.Max(0, (int)Math.Floor((pos.X - pad) * scale));
            int cy = Math.Max(0, (int)Math.Floor((pos.Y - pad) * scale));
            int cw = Math.Min(fullW - cx, (int)Math.Ceiling((capsule.ActualWidth + pad * 2) * scale));
            int ch = Math.Min(fullH - cy, (int)Math.Ceiling((capsule.ActualHeight + pad * 2) * scale));
            var cropped = new CroppedBitmap(rtb, new Int32Rect(cx, cy, Math.Max(1, cw), Math.Max(1, ch)));

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(cropped));
            using var fs = File.Create(filePath);
            encoder.Save(fs);
        }

        var (r1, c1) = win.PreparePreview("大圆角浅色半透明胶囊，和微信官方绿色浮窗风格一致。", Core.BridgeStyle.LightGlass, 28);
        SaveVisual(r1, c1, Path.Combine(outputDir, "bridge_capsule_1line.png"), false);

        var (r2, c2) = win.PreparePreview(
            "如果一次说一大段话，文字会自动在胶囊里平滑换行并向上生长，外层透明画布尺寸不变，所以绝对不会先溢出屏幕再突然把框变大，整体观感顺滑自然。",
            Core.BridgeStyle.LightGlass, 135);
        SaveVisual(r2, c2, Path.Combine(outputDir, "bridge_capsule_multi.png"), false);

        var (r3, c3) = win.PreparePreview("深色半透明极光胶囊也同步升级为同等大圆角与柔光阴影。", Core.BridgeStyle.DarkGlass, 62);
        SaveVisual(r3, c3, Path.Combine(outputDir, "bridge_capsule_dark.png"), true);

        win.Hide();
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
