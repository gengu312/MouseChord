using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MouseChord.Win.Core;
using MouseChord.Win.Native;

namespace MouseChord.Win.UI;

/// <summary>
/// Sleek bottom-center floating Voice Bridge Capsule hosting a native Win32 EDIT control.
/// When the user triggers voice input while focused on a UU Remote macOS window, this capsule
/// briefly holds foreground focus so GameViewer's keyboard hook goes pass-through and WeType
/// commits polished Chinese/English text via native TSF, then seamlessly restores focus to
/// GameViewer and pastes into macOS via Alt+V (Command+V).
/// </summary>
public sealed class VoiceBridgeForm : Form
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly Panel _dotPanel;
    private readonly Label _headerLabel;
    private readonly Label _hintLabel;
    private readonly TextBox _editBox;

    private IntPtr _remoteHwnd;
    private string _targetTitle = "";
    private uint _clipSeqAtOpen;
    private long _lastTextChangeTick;
    private bool _isFinalizing;
    private long _finalizeStartedTick;
    private bool _weTypeSeenActive;
    private long _weTypeHiddenSinceTick;

    public bool IsSessionOpen { get; private set; }
    public bool IsFinalizing => _isFinalizing;
    public IntPtr RemoteHwnd => _remoteHwnd;
    public string CurrentText => _editBox.Text;

    public event Action<IntPtr, string>? TextReadyForRemote;
    public event Action<IntPtr>? SessionCancelled;

    public VoiceBridgeForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(24, 27, 34);
        ForeColor = Color.FromArgb(242, 245, 250);
        Size = new Size(460, 108);
        Padding = new Padding(16, 12, 16, 12);
        DoubleBuffered = true;

        var topRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = 24,
            BackColor = Color.Transparent
        };

        _dotPanel = new Panel
        {
            Size = new Size(10, 10),
            Location = new Point(0, 6),
            BackColor = Color.FromArgb(99, 102, 241)
        };
        _dotPanel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var clearBrush = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(clearBrush, _dotPanel.ClientRectangle);
            using var brush = new SolidBrush(_isFinalizing ? Color.FromArgb(34, 197, 94) : Color.FromArgb(99, 102, 241));
            e.Graphics.FillEllipse(brush, 0, 0, 9, 9);
        };

        _headerLabel = new Label
        {
            AutoSize = true,
            Location = new Point(16, 2),
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(242, 245, 250),
            BackColor = Color.Transparent,
            Text = "语音透传"
        };

        _hintLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Right,
            Width = 175,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font("Microsoft YaHei UI", 8.2f),
            ForeColor = Color.FromArgb(148, 163, 184),
            BackColor = Color.Transparent,
            Text = "松开/按任意键上屏 · Esc 取消"
        };

        topRow.Controls.Add(_dotPanel);
        topRow.Controls.Add(_headerLabel);
        topRow.Controls.Add(_hintLabel);

        _editBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            WordWrap = true,
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(32, 36, 46),
            ForeColor = Color.FromArgb(248, 250, 252),
            Font = new Font("Microsoft YaHei UI", 11f),
            ImeMode = ImeMode.On,
            Margin = new Padding(0, 8, 0, 0)
        };
        _editBox.TextChanged += (_, _) =>
        {
            _lastTextChangeTick = Environment.TickCount64;
        };

        var editHost = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(10, 8, 10, 8),
            BackColor = Color.FromArgb(32, 36, 46)
        };
        editHost.Controls.Add(_editBox);

        var spacer = new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Color.Transparent };

        Controls.Add(editHost);
        Controls.Add(spacer);
        Controls.Add(topRow);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            int border = 0x00463A32; // subtle muted border (COLORREF BGR)
            DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows builds
        }
    }

    public void OpenForRemote(IntPtr remoteHwnd, string targetTitle)
    {
        _remoteHwnd = remoteHwnd;
        _targetTitle = targetTitle;
        _isFinalizing = false;
        _weTypeSeenActive = false;
        _weTypeHiddenSinceTick = 0;
        _clipSeqAtOpen = Win32.GetClipboardSequenceNumber();
        _lastTextChangeTick = Environment.TickCount64;
        IsSessionOpen = true;

        _editBox.Clear();
        _headerLabel.Text = $"语音透传 → {targetTitle}";
        _hintLabel.Text = "松开/按任意键上屏 · Esc 取消";
        _dotPanel.Invalidate();

        PositionOnRemoteMonitor(remoteHwnd);
        if (!Visible)
            Show();

        Win32.ForceForeground(Handle);
        _editBox.Focus();
    }

    public void BeginFinalize()
    {
        if (!IsSessionOpen || _isFinalizing) return;
        _isFinalizing = true;
        _finalizeStartedTick = Environment.TickCount64;
        _weTypeHiddenSinceTick = 0;
        _headerLabel.Text = $"正在发送到 {_targetTitle}…";
        _hintLabel.Text = "等待微信输入法整理完成";
        _dotPanel.Invalidate();
    }

    /// <summary>
    /// Polled every ~45ms while open to observe WeType recording/polishing completion
    /// and deliver finalized text cleanly to the remote macOS window.
    /// </summary>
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
        if (monitor != IntPtr.Zero && Win32.GetMonitorInfo(monitor, ref mi))
        {
            int workW = mi.rcWork.Right - mi.rcWork.Left;
            int x = mi.rcWork.Left + Math.Max(16, (workW - Width) / 2);
            int y = mi.rcWork.Bottom - Height - 56;
            Location = new Point(x, y);
        }
        else
        {
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - 56);
        }
    }
}
