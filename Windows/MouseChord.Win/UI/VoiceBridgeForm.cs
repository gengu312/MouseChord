using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using MouseChord.Win.Core;
using MouseChord.Win.Native;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfPoint = System.Windows.Point;
using WpfRectangle = System.Windows.Shapes.Rectangle;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace MouseChord.Win.UI;

/// <summary>
/// Hardware-accelerated layered WPF capsule Voice Bridge ("大圆角流光胶囊").
/// Uses a fixed-height transparent outer window with a bottom-aligned rounded capsule
/// so wrapped multi-line dictation expands upward atomically in a single GPU frame —
/// zero overflow flash, zero Win32 window-resize jump, silky 26-DIP WeType-style pill corners,
/// and smooth 60fps flowing aurora rim.
/// </summary>
public sealed class VoiceBridgeForm : Window, IDisposable
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const double OuterWindowWidthDip = 684;
    private const double OuterWindowHeightDip = 288;
    private const double CardWidthDip = 620;
    private const double CardMinHeightDip = 56;
    private const double CardMaxHeightDip = 224;
    private const double CardBottomMarginDip = 26; // transparent room below capsule for soft shadow
    private const double ClearanceAboveWorkBottomDip = 122; // floats cleanly above WeType's green pill

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private readonly Grid _rootHost;
    private readonly Grid _capsuleStack;
    private readonly Border _outerGlowBorder;
    private readonly Border _rimBorder;
    private readonly Border _surfaceBorder;
    private readonly Border _innerSheenBorder;
    private readonly WpfTextBox _textBox;
    private readonly Ellipse _waveHalo;
    private readonly WpfRectangle[] _waveBars = new WpfRectangle[3];
    private readonly ScaleTransform[] _waveScales = new ScaleTransform[3];
    private readonly RotateTransform _auroraRotate = new(28, 0.5, 0.5);
    private readonly RotateTransform _glowRotate = new(28, 0.5, 0.5);
    private readonly DropShadowEffect _shadowEffect;

    private LinearGradientBrush _rimBrush = null!;
    private LinearGradientBrush _glowBrush = null!;

    private BridgeStyle _style = BridgeStyle.LightGlass;
    private IntPtr _remoteHwnd;
    private uint _clipSeqAtOpen;
    private long _lastTextChangeTick;
    private bool _isFinalizing;
    private long _finalizeStartedTick;
    private bool _weTypeSeenActive;
    private long _weTypeHiddenSinceTick;
    private bool _disposed;

    public bool IsSessionOpen { get; private set; }
    public bool IsFinalizing => _isFinalizing;
    public IntPtr RemoteHwnd => _remoteHwnd;
    public string CurrentText => _textBox.Text;

    public event Action<IntPtr, string>? TextReadyForRemote;
    public event Action<IntPtr>? SessionCancelled;

    public VoiceBridgeForm()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = WpfBrushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Width = OuterWindowWidthDip;
        Height = OuterWindowHeightDip;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        _shadowEffect = new DropShadowEffect
        {
            BlurRadius = 22,
            ShadowDepth = 5,
            Direction = 270,
            Opacity = 0.14,
            Color = WpfColor.FromRgb(15, 23, 42)
        };

        // Soft ambient aurora halo behind the capsule rim
        _outerGlowBorder = new Border
        {
            CornerRadius = new CornerRadius(28),
            BorderThickness = new Thickness(3.2),
            Background = WpfBrushes.Transparent,
            Opacity = 0.34,
            IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = 9, KernelType = KernelType.Gaussian }
        };

        // Crisp concentric flowing aurora rim (CornerRadius 28 wraps inner 25.8 cleanly)
        _rimBorder = new Border
        {
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(2.2),
            Effect = _shadowEffect
        };

        // Translucent frosted porcelain card (text inside stays 100% opaque & razor sharp!)
        _surfaceBorder = new Border
        {
            CornerRadius = new CornerRadius(25.8),
            MinHeight = CardMinHeightDip,
            MaxHeight = CardMaxHeightDip,
            ClipToBounds = true
        };

        // Delicate 1px inner top glass sheen
        _innerSheenBorder = new Border
        {
            CornerRadius = new CornerRadius(25.8),
            BorderThickness = new Thickness(1),
            Background = WpfBrushes.Transparent,
            IsHitTestVisible = false
        };

        var cardGrid = new Grid();
        var contentGrid = new Grid();
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Serene 3-bar breathing voice wave motif on the left (pinned cleanly to line 1 center!)
        var motifContainer = new Grid
        {
            Width = 28,
            Height = 28,
            Margin = new Thickness(15, 14, 10, 14),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };

        _waveHalo = new Ellipse
        {
            Width = 28,
            Height = 28,
            Fill = new SolidColorBrush(WpfColor.FromArgb(30, 16, 185, 129))
        };
        motifContainer.Children.Add(_waveHalo);

        var barsPanel = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        double[] barHeights = [9, 15, 10];
        for (int i = 0; i < 3; i++)
        {
            _waveScales[i] = new ScaleTransform(1.0, 1.0);
            _waveBars[i] = new WpfRectangle
            {
                Width = 3.0,
                Height = barHeights[i],
                RadiusX = 1.5,
                RadiusY = 1.5,
                Margin = new Thickness(i == 0 ? 0 : 2.6, 0, 0, 0),
                Fill = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129)),
                RenderTransformOrigin = new WpfPoint(0.5, 0.5),
                RenderTransform = _waveScales[i]
            };
            barsPanel.Children.Add(_waveBars[i]);
        }
        motifContainer.Children.Add(barsPanel);
        Grid.SetColumn(motifContainer, 0);
        contentGrid.Children.Add(motifContainer);

        // Native WPF TSF-enabled TextBox: auto-wraps & grows upward atomically with zero overflow flash!
        _textBox = new WpfTextBox
        {
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0, 15, 22, 15),
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = 16.5,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalContentAlignment = VerticalAlignment.Top,
            MaxHeight = CardMaxHeightDip - 30,
            IsUndoEnabled = false,
            CaretBrush = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129)),
            SelectionBrush = new SolidColorBrush(WpfColor.FromArgb(64, 56, 189, 248))
        };
        TextOptions.SetTextFormattingMode(_textBox, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(_textBox, TextRenderingMode.ClearType);
        InputMethod.SetIsInputMethodEnabled(_textBox, true);
        InputMethod.SetPreferredImeState(_textBox, InputMethodState.On);

        _textBox.TextChanged += (_, _) =>
        {
            _lastTextChangeTick = Environment.TickCount64;
            _textBox.ScrollToEnd();
        };

        Grid.SetColumn(_textBox, 1);
        contentGrid.Children.Add(_textBox);

        cardGrid.Children.Add(contentGrid);
        cardGrid.Children.Add(_innerSheenBorder);
        _surfaceBorder.Child = cardGrid;
        _rimBorder.Child = _surfaceBorder;

        _capsuleStack = new Grid
        {
            Width = CardWidthDip,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, CardBottomMarginDip)
        };
        _capsuleStack.Children.Add(_outerGlowBorder);
        _capsuleStack.Children.Add(_rimBorder);

        _rootHost = new Grid { Background = WpfBrushes.Transparent };
        _rootHost.Children.Add(_capsuleStack);
        Content = _rootHost;

        BuildAuroraBrushes(finalizing: false);
        ApplyStyle(BridgeStyle.LightGlass);

        SourceInitialized += (_, _) => ApplyToolWindowStyle();
    }

    private void ApplyToolWindowStyle()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW));
        }
        catch { }
    }

    private void BuildAuroraBrushes(bool finalizing)
    {
        GradientStopCollection stops = finalizing
            ? new GradientStopCollection
            {
                new(WpfColor.FromRgb(16, 185, 129), 0.00),
                new(WpfColor.FromRgb(6, 182, 212), 0.35),
                new(WpfColor.FromRgb(52, 211, 153), 0.70),
                new(WpfColor.FromRgb(16, 185, 129), 1.00),
            }
            : new GradientStopCollection
            {
                new(WpfColor.FromRgb(52, 211, 153), 0.00),  // fresh mint emerald
                new(WpfColor.FromRgb(45, 212, 191), 0.25),  // healthy aqua teal
                new(WpfColor.FromRgb(56, 189, 248), 0.50),  // clean sky cyan
                new(WpfColor.FromRgb(129, 140, 248), 0.76), // soft periwinkle mist
                new(WpfColor.FromRgb(52, 211, 153), 1.00),  // seamless loop
            };

        _rimBrush = new LinearGradientBrush(stops, new WpfPoint(0, 0), new WpfPoint(1, 1))
        {
            RelativeTransform = _auroraRotate
        };
        _glowBrush = new LinearGradientBrush(stops.Clone(), new WpfPoint(0, 0), new WpfPoint(1, 1))
        {
            RelativeTransform = _glowRotate
        };

        _rimBorder.Background = _rimBrush;
        _outerGlowBorder.BorderBrush = _glowBrush;

        var accent = finalizing
            ? WpfColor.FromRgb(6, 182, 212)
            : WpfColor.FromRgb(16, 185, 129);
        _waveHalo.Fill = new SolidColorBrush(WpfColor.FromArgb(_style == BridgeStyle.DarkGlass ? (byte)42 : (byte)30, accent.R, accent.G, accent.B));
        foreach (var bar in _waveBars)
            bar.Fill = new SolidColorBrush(accent);
    }

    private void StartAnimations(bool fast)
    {
        double orbitSec = fast ? 1.5 : 3.8;
        var orbit = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(orbitSec))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        _auroraRotate.BeginAnimation(RotateTransform.AngleProperty, orbit);
        _glowRotate.BeginAnimation(RotateTransform.AngleProperty, orbit.Clone());

        double[] durations = fast ? [0.45, 0.55, 0.48] : [0.95, 1.15, 1.02];
        double[] delays = [0.0, 0.18, 0.36];
        for (int i = 0; i < 3; i++)
        {
            var pulse = new DoubleAnimation(0.55, 1.12, TimeSpan.FromSeconds(durations[i]))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromSeconds(delays[i]),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            _waveScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        }
    }

    private void StopAnimations()
    {
        _auroraRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        _glowRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        for (int i = 0; i < 3; i++)
            _waveScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    public void ApplyStyle(BridgeStyle style)
    {
        _style = style;
        if (style == BridgeStyle.DarkGlass)
        {
            Width = OuterWindowWidthDip;
            Height = OuterWindowHeightDip;
            _capsuleStack.Visibility = Visibility.Visible;
            _surfaceBorder.Background = new SolidColorBrush(WpfColor.FromArgb(232, 22, 27, 36));
            _innerSheenBorder.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(34, 255, 255, 255));
            _textBox.Foreground = new SolidColorBrush(WpfColor.FromRgb(244, 247, 255));
            _outerGlowBorder.Opacity = 0.44;
            _shadowEffect.Opacity = 0.34;
            Opacity = 1.0;
        }
        else if (style == BridgeStyle.Hidden)
        {
            Width = 4;
            Height = 4;
            // Keep visual tree Visible so _textBox stays TSF-focusable; near-zero opacity is invisible to the eye
            _capsuleStack.Visibility = Visibility.Visible;
            Opacity = 0.004;
        }
        else // LightGlass (default)
        {
            Width = OuterWindowWidthDip;
            Height = OuterWindowHeightDip;
            _capsuleStack.Visibility = Visibility.Visible;
            _surfaceBorder.Background = new SolidColorBrush(WpfColor.FromArgb(240, 252, 254, 255));
            _innerSheenBorder.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(170, 255, 255, 255));
            _textBox.Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42));
            _outerGlowBorder.Opacity = 0.34;
            _shadowEffect.Opacity = 0.14;
            Opacity = 1.0;
        }

        BuildAuroraBrushes(_isFinalizing);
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
        _textBox.Clear();
        PositionOnRemoteMonitor(remoteHwnd);

        if (!IsVisible)
            Show();

        if (_style != BridgeStyle.Hidden)
        {
            // Silky 140ms fade-in + 60fps GPU flowing aurora
            BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            StartAnimations(fast: false);
        }

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        Win32.ForceForeground(hwnd);
        Activate();
        _textBox.Focus();
        Keyboard.Focus(_textBox);
        _textBox.CaretIndex = _textBox.Text.Length;
    }

    /// <summary>
    /// Configures sample state for offscreen high-DPI visual QA rendering.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_disposed)
        {
            e.Cancel = true;
            CancelAndRestore();
            return;
        }
        base.OnClosing(e);
    }

    public (FrameworkElement Root, FrameworkElement Capsule) PreparePreview(string sampleText, BridgeStyle style, double angleDeg = 28)
    {
        _isFinalizing = false;
        ApplyStyle(style);
        StopAnimations();
        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;
        _auroraRotate.Angle = angleDeg;
        _glowRotate.Angle = angleDeg;
        _waveScales[0].ScaleY = 0.78;
        _waveScales[1].ScaleY = 1.05;
        _waveScales[2].ScaleY = 0.85;
        _textBox.Text = sampleText;
        _textBox.CaretIndex = _textBox.Text.Length;
        _rootHost.Measure(new System.Windows.Size(OuterWindowWidthDip, OuterWindowHeightDip));
        _rootHost.Arrange(new Rect(0, 0, OuterWindowWidthDip, OuterWindowHeightDip));
        _rootHost.UpdateLayout();
        return (_rootHost, _capsuleStack);
    }

    public void BeginFinalize()
    {
        if (!IsSessionOpen || _isFinalizing) return;
        _isFinalizing = true;
        _finalizeStartedTick = Environment.TickCount64;
        _weTypeHiddenSinceTick = 0;
        BuildAuroraBrushes(finalizing: true);
        if (_style != BridgeStyle.Hidden && IsVisible)
            StartAnimations(fast: true);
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
        bool neverStartedAndEmpty = !_weTypeSeenActive && sinceFinalize >= 550 && string.IsNullOrEmpty(_textBox.Text);

        if (!settledAfterHide && !timedOut && !neverStartedAndEmpty)
            return;

        CompleteDelivery(clipboardOwnedByWeType);
    }

    private void CompleteDelivery(bool clipboardOwnedByWeType)
    {
        IntPtr target = _remoteHwnd;
        string boxText = _textBox.Text;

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
        StopAnimations();
        BeginAnimation(OpacityProperty, null);
        IsSessionOpen = false;
        _isFinalizing = false;
        _textBox.Clear();
        if (IsVisible)
            Hide();
    }

    private void PositionOnRemoteMonitor(IntPtr remoteHwnd)
    {
        IntPtr monitor = Win32.MonitorFromWindow(remoteHwnd, Win32.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        double scale = 1.0;
        uint dpi = Win32.GetDpiForWindow(remoteHwnd != IntPtr.Zero ? remoteHwnd : new WindowInteropHelper(this).EnsureHandle());
        if (dpi > 0) scale = dpi / 96.0;

        double workLeft, workTop, workWidth, workHeight;
        if (monitor != IntPtr.Zero && Win32.GetMonitorInfo(monitor, ref mi))
        {
            workLeft = mi.rcWork.Left / scale;
            workTop = mi.rcWork.Top / scale;
            workWidth = (mi.rcWork.Right - mi.rcWork.Left) / scale;
            workHeight = (mi.rcWork.Bottom - mi.rcWork.Top) / scale;
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            workLeft = wa.Left;
            workTop = wa.Top;
            workWidth = wa.Width;
            workHeight = wa.Height;
        }

        if (_style == BridgeStyle.Hidden)
        {
            Left = workLeft + 8;
            Top = workTop + workHeight - 8;
            return;
        }

        // Visible capsule bottom sits ClearanceAboveWorkBottomDip above workArea bottom.
        // Outer transparent window extends CardBottomMarginDip below the capsule for shadow room.
        double visibleBottomY = workTop + workHeight - ClearanceAboveWorkBottomDip;
        double outerTop = visibleBottomY + CardBottomMarginDip - OuterWindowHeightDip;
        Left = workLeft + Math.Max(8, (workWidth - OuterWindowWidthDip) / 2.0);
        Top = Math.Max(workTop + 4, outerTop);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAnimations();
        try { Close(); } catch { }
    }
}
