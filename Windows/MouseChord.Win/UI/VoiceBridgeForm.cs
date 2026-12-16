using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseChord.Win.Core;
using MouseChord.Win.Native;

namespace MouseChord.Win.UI;

/// <summary>
/// Minimal, distraction-free floating Voice Bridge card with a smooth flowing aurora border
/// ("流转流光效果") hosting a native Win32 EDIT control for WeType TSF compatibility.
/// Zero redundant titles or device labels; sits cleanly above WeType's bottom-center green pill
/// with generous clearance and auto-expands height smoothly as dictated text wraps.
/// </summary>
public sealed class VoiceBridgeForm : Form
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;
    private const int WS_CLIPCHILDREN = 0x02000000;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

    private readonly TextBox _editBox;
    private readonly System.Windows.Forms.Timer _animTimer;

    private BridgeStyle _style = BridgeStyle.LightGlass;
    private IntPtr _remoteHwnd;
    private uint _clipSeqAtOpen;
    private long _lastTextChangeTick;
    private bool _isFinalizing;
    private long _finalizeStartedTick;
    private bool _weTypeSeenActive;
    private long _weTypeHiddenSinceTick;
    private float _dpiScale = 1.0f;
    private Rectangle _monitorWorkArea;
    private int _currentHeightDip = 68;

    // Flowing aurora animation state (only runs while visible)
    private float _flowAngleDeg;
    private float _pulsePhase;
    private double _targetOpacity = 0.93;

    // Palette
    private Color _surfaceColor = Color.FromArgb(252, 253, 255);
    private Color _textPrimary = Color.FromArgb(15, 23, 42);
    private Color[] _flowColors =
    [
        Color.FromArgb(52, 211, 153),  // fresh mint emerald (harmonizes with WeType green)
        Color.FromArgb(56, 189, 248),  // clean sky cyan
        Color.FromArgb(129, 140, 248), // soft indigo mist
        Color.FromArgb(45, 212, 191),  // healthy aqua teal
        Color.FromArgb(52, 211, 153),  // seamless wrap
    ];
    private Color[] _sendColors =
    [
        Color.FromArgb(16, 185, 129),
        Color.FromArgb(6, 182, 212),
        Color.FromArgb(52, 211, 153),
        Color.FromArgb(16, 185, 129),
    ];

    public bool IsSessionOpen { get; private set; }
    public bool IsFinalizing => _isFinalizing;
    public IntPtr RemoteHwnd => _remoteHwnd;
    public string CurrentText => _editBox.Text;

    public event Action<IntPtr, string>? TextReadyForRemote;
    public event Action<IntPtr>? SessionCancelled;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= WS_CLIPCHILDREN;
            return cp;
        }
    }

    public VoiceBridgeForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Opacity = 0.93;

        _editBox = new TextBox
        {
            Multiline = true,
            WordWrap = true,
            BorderStyle = BorderStyle.None,
            ImeMode = ImeMode.On,
            ScrollBars = ScrollBars.None
        };
        _editBox.TextChanged += (_, _) =>
        {
            _lastTextChangeTick = Environment.TickCount64;
            AdjustHeightToContent();
        };

        Controls.Add(_editBox);

        _animTimer = new System.Windows.Forms.Timer { Interval = 25 }; // smooth ~40fps
        _animTimer.Tick += (_, _) => OnAnimTick();

        ApplyStyle(BridgeStyle.LightGlass);
        ApplyMetricsForDpi(1.0f);
    }

    private int S(double dip) => (int)Math.Round(dip * _dpiScale);

    private void OnAnimTick()
    {
        if (!Visible || _style == BridgeStyle.Hidden)
        {
            _animTimer.Stop();
            return;
        }

        // Smooth continuous aurora orbit (~3.6s per cycle, speeds up subtly while sending)
        _flowAngleDeg = (_flowAngleDeg + (_isFinalizing ? 6.5f : 2.6f)) % 360f;
        _pulsePhase = (_pulsePhase + (_isFinalizing ? 0.22f : 0.10f)) % ((float)(Math.PI * 2));

        // Gentle fade-in toward target opacity
        if (Opacity < _targetOpacity)
            Opacity = Math.Min(_targetOpacity, Opacity + 0.14);

        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        using var bg = new SolidBrush(_surfaceColor);
        g.FillRectangle(bg, ClientRectangle);

        if (_style == BridgeStyle.Hidden || Width < 20 || Height < 20)
            return;

        float borderW = Math.Max(2.0f, 2.4f * _dpiScale);
        float inset = borderW / 2f + 0.5f;
        var borderRect = new RectangleF(inset, inset, Width - inset * 2f - 1f, Height - inset * 2f - 1f);
        // Match Windows 11 DWM DWMWCP_ROUND (8 DIP) so the aurora rim hugs native rounded corners cleanly
        float radius = Math.Max(4f, 8.0f * _dpiScale - inset);

        var palette = _isFinalizing ? _sendColors : _flowColors;
        using var path = RoundedRectF(borderRect, radius);

        // Soft outer luminous aura
        using (var auraBrush = new LinearGradientBrush(ClientRectangle, palette[0], palette[1], _flowAngleDeg, false))
        {
            auraBrush.InterpolationColors = BuildColorBlend(palette, _style == BridgeStyle.DarkGlass ? 150 : 120);
            using var auraPen = new Pen(auraBrush, borderW + 2.4f * _dpiScale) { LineJoin = LineJoin.Round };
            g.DrawPath(auraPen, path);
        }

        // Crisp flowing gradient rim
        using (var rimBrush = new LinearGradientBrush(ClientRectangle, palette[0], palette[1], _flowAngleDeg, false))
        {
            rimBrush.InterpolationColors = BuildColorBlend(palette, _style == BridgeStyle.DarkGlass ? 235 : 220);
            using var rimPen = new Pen(rimBrush, borderW) { LineJoin = LineJoin.Round };
            g.DrawPath(rimPen, path);
        }

        // Minimal breathing voice wave motif on the left (3 serene vertical bars, zero text clutter)
        DrawLeftWaveMotif(g);
    }

    private void DrawLeftWaveMotif(Graphics g)
    {
        float cx = S(26);
        float cy = Height / 2f;
        float barW = Math.Max(2.5f, 3.0f * _dpiScale);
        float gap = Math.Max(3.5f, 4.2f * _dpiScale);
        float[] baseH = [8f, 15f, 10f];
        float[] phaseOff = [0f, 1.1f, 2.2f];

        Color barColor = _isFinalizing
            ? Color.FromArgb(6, 182, 212)
            : Color.FromArgb(16, 185, 129);

        // Subtle soft halo behind the motif
        float haloR = S(14);
        using (var halo = new SolidBrush(Color.FromArgb(_style == BridgeStyle.DarkGlass ? 32 : 26, barColor)))
            g.FillEllipse(halo, cx - haloR, cy - haloR, haloR * 2, haloR * 2);

        using var brush = new SolidBrush(barColor);
        for (int i = -1; i <= 1; i++)
        {
            float wave = 0.55f + 0.45f * MathF.Sin(_pulsePhase + phaseOff[i + 1]);
            float h = S(baseH[i + 1]) * wave;
            float x = cx + i * (barW + gap) - barW / 2f;
            float y = cy - h / 2f;
            using var barPath = RoundedRectF(new RectangleF(x, y, barW, Math.Max(barW, h)), barW / 2f);
            g.FillPath(brush, barPath);
        }
    }

    private static ColorBlend BuildColorBlend(Color[] colors, int alpha)
    {
        var blend = new ColorBlend(colors.Length);
        for (int i = 0; i < colors.Length; i++)
        {
            blend.Positions[i] = (float)i / (colors.Length - 1);
            blend.Colors[i] = Color.FromArgb(alpha, colors[i]);
        }
        return blend;
    }

    private static GraphicsPath RoundedRectF(RectangleF b, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(b.Width, b.Height));
        var path = new GraphicsPath();
        path.AddArc(b.X, b.Y, d, d, 180, 90);
        path.AddArc(b.Right - d, b.Y, d, d, 270, 90);
        path.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
        path.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void ApplyStyle(BridgeStyle style)
    {
        _style = style;
        if (style == BridgeStyle.DarkGlass)
        {
            _surfaceColor = Color.FromArgb(24, 28, 36);
            _textPrimary = Color.FromArgb(245, 248, 255);
            _targetOpacity = 0.90;
        }
        else if (style == BridgeStyle.Hidden)
        {
            _surfaceColor = Color.FromArgb(252, 253, 255);
            _targetOpacity = 0.0;
            Opacity = 0.0;
        }
        else // LightGlass (default)
        {
            _surfaceColor = Color.FromArgb(252, 253, 255);
            _textPrimary = Color.FromArgb(15, 23, 42);
            _targetOpacity = 0.93;
        }

        BackColor = _surfaceColor;
        ForeColor = _textPrimary;
        _editBox.BackColor = _surfaceColor;
        _editBox.ForeColor = _textPrimary;

        if (IsHandleCreated)
            ApplyDwmAttributes();

        Invalidate();
    }

    private float _appliedFontScale;

    private void ApplyMetricsForDpi(float scale)
    {
        _dpiScale = Math.Clamp(scale, 1.0f, 3.0f);

        if (_style == BridgeStyle.Hidden)
        {
            Size = new Size(4, 4);
            return;
        }

        if (Math.Abs(_appliedFontScale - _dpiScale) > 0.01f)
        {
            var oldEditFont = _editBox.Font;
            _editBox.Font = new Font("Microsoft YaHei UI", 17.5f * _dpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
            if (_appliedFontScale > 0)
                oldEditFont?.Dispose();
            _appliedFontScale = _dpiScale;
        }

        _currentHeightDip = 64;
        Size = new Size(S(580), S(_currentHeightDip));
        LayoutEditArea();
    }

    private void LayoutEditArea()
    {
        if (_style == BridgeStyle.Hidden) return;
        int left = S(50);
        int rightPad = S(22);
        int top = S(18);
        int bottomPad = S(16);
        int w = Math.Max(40, Width - left - rightPad);
        int h = Math.Max(20, Height - top - bottomPad);

        _editBox.Location = new Point(left, top);
        _editBox.Size = new Size(w, h);
    }

    private void AdjustHeightToContent()
    {
        if (_style == BridgeStyle.Hidden || !IsHandleCreated) return;
        string txt = _editBox.Text;
        int desiredDip = 64;
        if (!string.IsNullOrEmpty(txt))
        {
            var measured = TextRenderer.MeasureText(
                txt,
                _editBox.Font,
                new Size(Math.Max(100, _editBox.Width - S(4)), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            int contentDip = (int)Math.Ceiling(measured.Height / _dpiScale);
            desiredDip = Math.Clamp(contentDip + 36, 64, 148);
        }

        if (desiredDip == _currentHeightDip) return;
        int oldBottom = Bottom;
        _currentHeightDip = desiredDip;
        Height = S(_currentHeightDip);
        // Keep bottom edge anchored cleanly above WeType's green pill while growing upward!
        if (_monitorWorkArea.Height > 0)
            Top = Math.Max(_monitorWorkArea.Top + S(16), oldBottom - Height);
        LayoutEditArea();
        Invalidate();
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
            // Suppress static DWM border so our flowing aurora rim shines cleanly
            uint none = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref none, sizeof(uint));
        }
        catch { }
    }

    public void OpenForRemote(IntPtr remoteHwnd, string targetTitle, BridgeStyle style)
    {
        _remoteHwnd = remoteHwnd;
        _isFinalizing = false;
        _weTypeSeenActive = false;
        _weTypeHiddenSinceTick = 0;
        _clipSeqAtOpen = Win32.GetClipboardSequenceNumber();
        _lastTextChangeTick = Environment.TickCount64;
        IsSessionOpen = true;

        ApplyStyle(style);
        _editBox.Clear();

        if (!IsHandleCreated) CreateHandle();
        uint dpi = Win32.GetDpiForWindow(remoteHwnd != IntPtr.Zero ? remoteHwnd : Handle);
        ApplyMetricsForDpi(dpi > 0 ? dpi / 96.0f : 1.0f);

        PositionOnRemoteMonitor(remoteHwnd);

        if (_style != BridgeStyle.Hidden)
        {
            Opacity = 0.25; // start subtle fade-in
            _animTimer.Start();
        }
        else
        {
            Opacity = 0.0;
        }

        if (!Visible)
            Show();

        Win32.ForceForeground(Handle);
        _editBox.Focus();
    }

    /// <summary>
    /// Populates sample state for offscreen visual QA screenshot capture.
    /// </summary>
    public void PreparePreview(string sampleText, BridgeStyle style, float dpiScale, float angleDeg = 32f)
    {
        if (!IsHandleCreated) CreateHandle();
        _isFinalizing = false;
        _flowAngleDeg = angleDeg;
        _pulsePhase = 0.8f;
        ApplyStyle(style);
        Opacity = _targetOpacity;
        ApplyMetricsForDpi(dpiScale);
        _editBox.Text = sampleText;
        _editBox.SelectionStart = _editBox.TextLength;
        _editBox.SelectionLength = 0;
        AdjustHeightToContent();
        Invalidate();
    }

    public void BeginFinalize()
    {
        if (!IsSessionOpen || _isFinalizing) return;
        _isFinalizing = true;
        _finalizeStartedTick = Environment.TickCount64;
        _weTypeHiddenSinceTick = 0;
        Invalidate();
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
        _animTimer.Stop();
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
        if (monitor != IntPtr.Zero && Win32.GetMonitorInfo(monitor, ref mi))
        {
            _monitorWorkArea = new Rectangle(mi.rcWork.Left, mi.rcWork.Top,
                mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
        }
        else
        {
            _monitorWorkArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        }

        if (_style == BridgeStyle.Hidden)
        {
            Location = new Point(_monitorWorkArea.Left + 8, _monitorWorkArea.Bottom - 8);
            return;
        }

        // WeType's official green mic pill sits right above the Windows taskbar (~25..63 DIP above workArea.Bottom),
        // leaving too little room below it without clipping into the taskbar. Anchoring 124 DIP above workArea.Bottom
        // floats cohesively right above WeType's green pill + tooltips with generous clearance and upward auto-expansion.
        int clearanceAboveWorkBottom = S(124);
        int x = _monitorWorkArea.Left + Math.Max(16, (_monitorWorkArea.Width - Width) / 2);
        int y = Math.Max(_monitorWorkArea.Top + S(16), _monitorWorkArea.Bottom - Height - clearanceAboveWorkBottom);
        Location = new Point(x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animTimer.Dispose();
            if (_appliedFontScale > 0)
            {
                _editBox.Font?.Dispose();
                _appliedFontScale = 0;
            }
        }
        base.Dispose(disposing);
    }
}
