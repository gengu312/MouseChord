using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseChord.Win.Core;
using MouseChord.Win.Native;

namespace MouseChord.Win.UI;

/// <summary>
/// Airy, DPI-aware, translucent floating Voice Bridge card hosting a native Win32 EDIT control.
/// Positioned cleanly above WeType's bottom-center green microphone capsule so the two never overlap,
/// and supports a completely invisible (Hidden) mode as well as LightGlass and DarkGlass themes.
/// </summary>
public sealed class VoiceBridgeForm : Form
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly TableLayoutPanel _headerBar;
    private readonly Panel _leftCluster;
    private readonly Panel _dotPanel;
    private readonly Label _titleLabel;
    private readonly Label _targetPill;
    private readonly Label _hintLabel;
    private readonly Panel _divider;
    private readonly Panel _bodyHost;
    private readonly Label _placeholderLabel;
    private readonly TextBox _editBox;

    private BridgeStyle _style = BridgeStyle.LightGlass;
    private IntPtr _remoteHwnd;
    private string _targetTitle = "";
    private uint _clipSeqAtOpen;
    private long _lastTextChangeTick;
    private bool _isFinalizing;
    private long _finalizeStartedTick;
    private bool _weTypeSeenActive;
    private long _weTypeHiddenSinceTick;
    private float _dpiScale = 1.0f;

    // Theme palette (updated per BridgeStyle)
    private Color _surfaceColor = Color.FromArgb(250, 251, 254);
    private Color _textPrimary = Color.FromArgb(15, 23, 42);
    private Color _textSecondary = Color.FromArgb(100, 116, 139);
    private Color _textMuted = Color.FromArgb(148, 163, 184);
    private Color _dividerColor = Color.FromArgb(234, 239, 246);
    private Color _pillBg = Color.FromArgb(238, 242, 255);
    private Color _pillFg = Color.FromArgb(79, 70, 229);
    private Color _dotListening = Color.FromArgb(16, 185, 129);
    private Color _dotSending = Color.FromArgb(79, 70, 229);

    public bool IsSessionOpen { get; private set; }
    public bool IsFinalizing => _isFinalizing;
    public IntPtr RemoteHwnd => _remoteHwnd;
    public string CurrentText => _editBox.Text;

    public event Action<IntPtr, string>? TextReadyForRemote;
    public event Action<IntPtr>? SessionCancelled;

    public VoiceBridgeForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Opacity = 0.91;

        _dotPanel = new Panel
        {
            Size = new Size(12, 12),
            Margin = new Padding(0),
            BackColor = Color.Transparent
        };
        _dotPanel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var clear = new SolidBrush(_surfaceColor);
            e.Graphics.FillRectangle(clear, _dotPanel.ClientRectangle);
            int d = Math.Max(7, S(8));
            int ox = (_dotPanel.Width - d) / 2;
            int oy = (_dotPanel.Height - d) / 2;
            using var halo = new SolidBrush(Color.FromArgb(46, _isFinalizing ? _dotSending : _dotListening));
            e.Graphics.FillEllipse(halo, Math.Max(0, ox - 2), Math.Max(0, oy - 2), Math.Min(_dotPanel.Width - 1, d + 4), Math.Min(_dotPanel.Height - 1, d + 4));
            using var core = new SolidBrush(_isFinalizing ? _dotSending : _dotListening);
            e.Graphics.FillEllipse(core, ox, oy, d, d);
        };

        _titleLabel = new Label
        {
            AutoSize = true,
            Text = "语音透传",
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft
        };

        _targetPill = new Label
        {
            AutoSize = true,
            Text = "Mac",
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleCenter
        };
        _targetPill.Paint += PaintTargetPill;

        _leftCluster = new Panel
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        _leftCluster.Controls.Add(_dotPanel);
        _leftCluster.Controls.Add(_titleLabel);
        _leftCluster.Controls.Add(_targetPill);

        _hintLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            BackColor = Color.Transparent,
            Text = "松开 / 按任意键上屏 · Esc 取消",
            Margin = new Padding(0)
        };

        _headerBar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        _headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _headerBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _headerBar.Controls.Add(_leftCluster, 0, 0);
        _headerBar.Controls.Add(_hintLabel, 1, 0);

        _divider = new Panel
        {
            Dock = DockStyle.Top,
            Height = 1
        };

        _editBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            WordWrap = true,
            BorderStyle = BorderStyle.None,
            ImeMode = ImeMode.On,
            ScrollBars = ScrollBars.None
        };
        _editBox.TextChanged += (_, _) =>
        {
            _lastTextChangeTick = Environment.TickCount64;
            if (_placeholderLabel is not null)
                _placeholderLabel.Visible = string.IsNullOrEmpty(_editBox.Text);
        };

        _placeholderLabel = new Label
        {
            AutoSize = true,
            BackColor = Color.Transparent,
            Text = "请说话，微信输入法实时识别中…",
            Cursor = Cursors.IBeam
        };
        _placeholderLabel.Click += (_, _) => _editBox.Focus();

        _bodyHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent
        };
        _bodyHost.Controls.Add(_placeholderLabel);
        _bodyHost.Controls.Add(_editBox);
        _placeholderLabel.BringToFront();

        Controls.Add(_bodyHost);
        Controls.Add(_divider);
        Controls.Add(_headerBar);

        ApplyStyle(BridgeStyle.LightGlass);
        ApplyMetricsForDpi(1.0f);
    }

    private int S(double dip) => (int)Math.Round(dip * _dpiScale);

    private void PaintTargetPill(object? sender, PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var clear = new SolidBrush(_surfaceColor);
        e.Graphics.FillRectangle(clear, _targetPill.ClientRectangle);

        var rect = new Rectangle(0, 0, _targetPill.Width - 1, _targetPill.Height - 1);
        int radius = Math.Max(4, rect.Height / 2);
        using var path = RoundedRect(rect, radius);
        using var fill = new SolidBrush(_pillBg);
        e.Graphics.FillPath(fill, path);

        TextRenderer.DrawText(
            e.Graphics,
            _targetPill.Text,
            _targetPill.Font,
            rect,
            _pillFg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void ApplyStyle(BridgeStyle style)
    {
        _style = style;
        if (style == BridgeStyle.DarkGlass)
        {
            _surfaceColor = Color.FromArgb(26, 29, 38);
            _textPrimary = Color.FromArgb(245, 247, 252);
            _textSecondary = Color.FromArgb(203, 213, 225);
            _textMuted = Color.FromArgb(148, 163, 184);
            _dividerColor = Color.FromArgb(44, 50, 64);
            _pillBg = Color.FromArgb(43, 48, 72);
            _pillFg = Color.FromArgb(165, 180, 252);
            _dotListening = Color.FromArgb(52, 211, 153);
            _dotSending = Color.FromArgb(129, 140, 248);
            Opacity = 0.90;
        }
        else if (style == BridgeStyle.Hidden)
        {
            _surfaceColor = Color.FromArgb(250, 251, 254);
            Opacity = 0.0;
        }
        else // LightGlass (default)
        {
            _surfaceColor = Color.FromArgb(250, 251, 254);
            _textPrimary = Color.FromArgb(15, 23, 42);
            _textSecondary = Color.FromArgb(51, 65, 85);
            _textMuted = Color.FromArgb(148, 163, 184);
            _dividerColor = Color.FromArgb(232, 237, 245);
            _pillBg = Color.FromArgb(238, 242, 255);
            _pillFg = Color.FromArgb(79, 70, 229);
            _dotListening = Color.FromArgb(16, 185, 129);
            _dotSending = Color.FromArgb(79, 70, 229);
            Opacity = 0.91;
        }

        BackColor = _surfaceColor;
        ForeColor = _textPrimary;
        _titleLabel.ForeColor = _textSecondary;
        _hintLabel.ForeColor = _isFinalizing ? _pillFg : _textMuted;
        _divider.BackColor = _dividerColor;
        _editBox.BackColor = _surfaceColor;
        _editBox.ForeColor = _textPrimary;
        _placeholderLabel.ForeColor = _textMuted;

        if (IsHandleCreated)
            ApplyDwmAttributes();

        _dotPanel.Invalidate();
        _targetPill.Invalidate();
    }

    private void ApplyMetricsForDpi(float scale)
    {
        _dpiScale = Math.Clamp(scale, 1.0f, 3.0f);

        if (_style == BridgeStyle.Hidden)
        {
            Size = new Size(4, 4);
            return;
        }

        // Wide, calm, editorial proportions (600 x 114 logical DIPs)
        Size = new Size(S(600), S(114));
        Padding = new Padding(S(20), S(11), S(20), S(12));

        // Use Pixel fonts scaled cleanly by dpiScale so WinForms never double-scales!
        _titleLabel.Font = new Font("Microsoft YaHei UI", 13.0f * _dpiScale, FontStyle.Bold, GraphicsUnit.Pixel);
        _targetPill.Font = new Font("Microsoft YaHei UI", 11.5f * _dpiScale, FontStyle.Bold, GraphicsUnit.Pixel);
        _hintLabel.Font = new Font("Microsoft YaHei UI", 11.5f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
        _editBox.Font = new Font("Microsoft YaHei UI", 17.5f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
        _placeholderLabel.Font = new Font("Microsoft YaHei UI", 15.5f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);

        _headerBar.Height = S(28);
        _divider.Height = Math.Max(1, S(1));
        _bodyHost.Padding = new Padding(0, S(10), 0, 0);
        _placeholderLabel.Location = new Point(0, S(11));

        LayoutLeftCluster();
    }

    private void LayoutLeftCluster()
    {
        int h = _headerBar.Height;
        int dotBox = S(16);
        _dotPanel.Size = new Size(dotBox, dotBox);
        _dotPanel.Location = new Point(0, (h - dotBox) / 2);

        _titleLabel.PerformLayout();
        var titleSz = TextRenderer.MeasureText(_titleLabel.Text, _titleLabel.Font, Size.Empty, TextFormatFlags.NoPadding);
        _titleLabel.Location = new Point(_dotPanel.Right + S(6), (h - titleSz.Height) / 2);

        var pillTextSz = TextRenderer.MeasureText(_targetPill.Text, _targetPill.Font, Size.Empty, TextFormatFlags.NoPadding);
        int pillW = pillTextSz.Width + S(16);
        int pillH = pillTextSz.Height + S(6);
        _targetPill.AutoSize = false;
        _targetPill.Size = new Size(pillW, pillH);
        _targetPill.Location = new Point(_titleLabel.Left + titleSz.Width + S(8), (h - pillH) / 2);
        _targetPill.Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwmAttributes();
    }

    private void ApplyDwmAttributes()
    {
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            int dark = _style == BridgeStyle.DarkGlass ? 1 : 0;
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            // COLORREF is 0x00BBGGRR
            int border = _style == BridgeStyle.DarkGlass ? 0x004A3D34 : 0x00E8DFD6;
            DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
        catch { }
    }

    public void OpenForRemote(IntPtr remoteHwnd, string targetTitle, BridgeStyle style)
    {
        _remoteHwnd = remoteHwnd;
        _targetTitle = targetTitle;
        _isFinalizing = false;
        _weTypeSeenActive = false;
        _weTypeHiddenSinceTick = 0;
        _clipSeqAtOpen = Win32.GetClipboardSequenceNumber();
        _lastTextChangeTick = Environment.TickCount64;
        IsSessionOpen = true;

        ApplyStyle(style);
        _editBox.Clear();
        _placeholderLabel.Visible = true;
        _titleLabel.Text = "语音透传";
        _targetPill.Text = targetTitle;
        _hintLabel.Text = "松开 / 按任意键上屏 · Esc 取消";
        _hintLabel.ForeColor = _textMuted;

        if (!IsHandleCreated) CreateHandle();
        uint dpi = Win32.GetDpiForWindow(remoteHwnd != IntPtr.Zero ? remoteHwnd : Handle);
        ApplyMetricsForDpi(dpi > 0 ? dpi / 96.0f : 1.0f);

        PositionOnRemoteMonitor(remoteHwnd);
        if (!Visible)
            Show();

        Win32.ForceForeground(Handle);
        _editBox.Focus();
    }

    /// <summary>
    /// Populates sample state for offscreen/visual QA screenshot capture without affecting user windows.
    /// </summary>
    public void PreparePreview(string targetTitle, string sampleText, BridgeStyle style, float dpiScale)
    {
        _targetTitle = targetTitle;
        _isFinalizing = false;
        ApplyStyle(style);
        _titleLabel.Text = "语音透传";
        _targetPill.Text = targetTitle;
        _hintLabel.Text = "松开 / 按任意键上屏 · Esc 取消";
        ApplyMetricsForDpi(dpiScale);
        _editBox.Text = sampleText;
        _editBox.SelectionStart = _editBox.TextLength;
        _editBox.SelectionLength = 0;
        _placeholderLabel.Visible = string.IsNullOrEmpty(sampleText);
        LayoutLeftCluster();
    }

    public void BeginFinalize()
    {
        if (!IsSessionOpen || _isFinalizing) return;
        _isFinalizing = true;
        _finalizeStartedTick = Environment.TickCount64;
        _weTypeHiddenSinceTick = 0;
        _hintLabel.Text = "整理完成，正在上屏…";
        _hintLabel.ForeColor = _pillFg;
        _dotPanel.Invalidate();
    }

    public void PollFinalize(WeTypeStatus weType, bool clipboardOwnedByWeType, int settleDelayMs)
    {
        if (!IsSessionOpen) return;

        bool weTypeActiveNow = weType.VoiceWindowVisible || weType.MicState == RecordingInputState.Active;
        if (weTypeActiveNow)
            _weTypeSeenActive = true;

        if (!_isFinalizing) return;

        long now = Environment.TickCount64;
        long sinceFinalize = now - _finalizeStartedTick;

        if (!weTypeActiveNow)
        {
            if (_weTypeHiddenSinceTick == 0)
                _weTypeHiddenSinceTick = now;
        }
        else
        {
            _weTypeHiddenSinceTick = 0;
        }

        bool settledAfterHide = _weTypeHiddenSinceTick != 0
            && (now - _weTypeHiddenSinceTick >= settleDelayMs)
            && (now - _lastTextChangeTick >= settleDelayMs);

        bool timedOut = sinceFinalize >= 3000;
        bool neverStartedAndEmpty = !_weTypeSeenActive && sinceFinalize >= 550 && string.IsNullOrEmpty(_editBox.Text);

        if (!settledAfterHide && !timedOut && !neverStartedAndEmpty)
            return;

        CompleteDelivery(clipboardOwnedByWeType);
    }

    private void CompleteDelivery(bool clipboardOwnedByWeType)
    {
        IntPtr target = _remoteHwnd;
        string boxText = _editBox.Text;

        bool clipChanged = Win32.GetClipboardSequenceNumber() != _clipSeqAtOpen;
        string? clipText = (string.IsNullOrEmpty(boxText) && clipChanged && clipboardOwnedByWeType)
            ? Win32.TryGetClipboardText()
            : null;

        string? finalText = UuBridgePolicy.SelectTextForDelivery(boxText, clipText, clipChanged && clipboardOwnedByWeType);

        CloseVisualState();

        if (!string.IsNullOrEmpty(finalText))
            TextReadyForRemote?.Invoke(target, finalText);
        else
            SessionCancelled?.Invoke(target);
    }

    public void CancelAndRestore()
    {
        if (!IsSessionOpen) return;
        IntPtr target = _remoteHwnd;
        CloseVisualState();
        SessionCancelled?.Invoke(target);
    }

    private void CloseVisualState()
    {
        IsSessionOpen = false;
        _isFinalizing = false;
        _editBox.Clear();
        if (Visible)
            Hide();
    }

    private void PositionOnRemoteMonitor(IntPtr remoteHwnd)
    {
        IntPtr monitor = Win32.MonitorFromWindow(remoteHwnd, Win32.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Rectangle work;
        if (monitor != IntPtr.Zero && Win32.GetMonitorInfo(monitor, ref mi))
        {
            work = new Rectangle(mi.rcWork.Left, mi.rcWork.Top,
                mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
        }
        else
        {
            work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        }

        if (_style == BridgeStyle.Hidden)
        {
            Location = new Point(work.Left + 8, work.Bottom - 8);
            return;
        }

        // Sit cleanly above WeType's bottom-center green microphone capsule (~124 logical DIPs clearance)
        // so WeType's native pill and our airy preview card form a clean vertical stack with zero overlap.
        int clearanceAboveWorkBottom = S(124);
        int x = work.Left + Math.Max(16, (work.Width - Width) / 2);
        int y = Math.Max(work.Top + 16, work.Bottom - Height - clearanceAboveWorkBottom);
        Location = new Point(x, y);
    }
}
