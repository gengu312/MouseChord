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
/// Hardware-accelerated layered WPF capsule Voice Bridge ("大圆角半透明流光胶囊").
/// Uses a fixed-size transparent outer window dead-centered over the remote monitor,
/// hosting an elastically self-centering stadium pill that expands symmetrically outward
/// as text grows and then wraps upward atomically in a single GPU frame — zero overflow jump,
/// silky WeType-style fade-in/fade-out, and atomic focus handback before hiding to eliminate
/// any screen flash over maximized remote-desktop windows.
/// </summary>
public sealed class VoiceBridgeForm : Window, IDisposable
{
    private const double OuterWindowWidthDip = 684;
    private const double OuterWindowHeightDip = 288;
    private const double CardMinWidthDip = 220;
    private const double CardMaxWidthDip = 584;
    private const double CardMinHeightDip = 50;
    private const double CardMaxHeightDip = 220;
    private const double CardBottomMarginDip = 26; // transparent room below capsule for soft shadow
    private const double ClearanceAboveWorkBottomDip = 106; // paired cleanly above WeType's green pill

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
    private readonly TranslateTransform _capsuleTranslate = new(0, 0);
    private readonly ScaleTransform _capsuleScale = new(1.0, 1.0);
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
    private int _visualGen;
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
            BlurRadius = 20,
            ShadowDepth = 4,
            Direction = 270,
            Opacity = 0.12,
            Color = WpfColor.FromRgb(15, 23, 42)
        };

        // Soft ambient aurora halo behind the capsule rim
        _outerGlowBorder = new Border
        {
            CornerRadius = new CornerRadius(27),
            BorderThickness = new Thickness(2.8),
            Background = WpfBrushes.Transparent,
            Opacity = 0.24,
            IsHitTestVisible = false,
            Effect = new BlurEffect { Radius = 8, KernelType = KernelType.Gaussian }
        };

        // Crisp concentric flowing aurora rim (BorderBrush only — never fills behind the translucent glass!)
        _rimBorder = new Border
        {
            CornerRadius = new CornerRadius(27),
            BorderThickness = new Thickness(2.0),
            Background = WpfBrushes.Transparent,
            Effect = _shadowEffect
        };

        // Airy translucent frosted glass card (pure neutral frost; text inside stays 100% opaque & crisp)
        _surfaceBorder = new Border
        {
            CornerRadius = new CornerRadius(25),
            MinWidth = CardMinWidthDip,
            MaxWidth = CardMaxWidthDip,
            MinHeight = CardMinHeightDip,
            MaxHeight = CardMaxHeightDip,
            ClipToBounds = true
        };

        // Delicate 1px inner top-lit glass highlight
        _innerSheenBorder = new Border
        {
            CornerRadius = new CornerRadius(25),
            BorderThickness = new Thickness(1),
            Background = WpfBrushes.Transparent,
            IsHitTestVisible = false
        };

        var cardGrid = new Grid();
        var contentGrid = new Grid();
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Serene 3-bar breathing voice wave motif (26 DIP centered in 50 DIP single-line height -> 12+26+12)
        var motifContainer = new Grid
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(14, 12, 10, 12),
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };

        _waveHalo = new Ellipse
        {
            Width = 26,
            Height = 26,
            Fill = new SolidColorBrush(WpfColor.FromArgb(30, 16, 185, 129))
        };
        motifContainer.Children.Add(_waveHalo);

        var barsPanel = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        double[] barHeights = [8, 14, 9];
        for (int i = 0; i < 3; i++)
        {
            _waveScales[i] = new ScaleTransform(1.0, 1.0);
            _waveBars[i] = new WpfRectangle
            {
                Width = 2.8,
                Height = barHeights[i],
                RadiusX = 1.4,
                RadiusY = 1.4,
                Margin = new Thickness(i == 0 ? 0 : 2.5, 0, 0, 0),
                Fill = new SolidColorBrush(WpfColor.FromRgb(16, 185, 129)),
                RenderTransformOrigin = new WpfPoint(0.5, 0.5),
                RenderTransform = _waveScales[i]
            };
            barsPanel.Children.Add(_waveBars[i]);
        }
        motifContainer.Children.Add(barsPanel);
        Grid.SetColumn(motifContainer, 0);
        contentGrid.Children.Add(motifContainer);

        // Native WPF TSF-enabled TextBox: elastically centers horizontally up to CardMaxWidthDip,
        // then wraps smoothly upward inside the fixed transparent outer window.
        _textBox = new WpfTextBox
        {
            Background = WpfBrushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(0, 12, 18, 12),
            MinWidth = 148,
            MaxWidth = CardMaxWidthDip - 72,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI"),
            FontSize = 15.5,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            MaxHeight = CardMaxHeightDip - 24,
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

        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(_capsuleScale);
        transformGroup.Children.Add(_capsuleTranslate);

        _capsuleStack = new Grid
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, CardBottomMarginDip),
            RenderTransformOrigin = new WpfPoint(0.5, 1.0),
            RenderTransform = transformGroup
        };
        _capsuleStack.Children.Add(_outerGlowBorder);
        _capsuleStack.Children.Add(_rimBorder);

        _rootHost = new Grid { Background = WpfBrushes.Transparent };
        _rootHost.Children.Add(_capsuleStack);
        Content = _rootHost;

        BuildAuroraBrushes(finalizing: false);
        ApplyStyle(BridgeStyle.LightGlass);

        SourceInitialized += (_, _) => SetFadeOutWindowFlags(clickThrough: false);
    }

    private void SetFadeOutWindowFlags(bool clickThrough)
    {
        IsHitTestVisible = !clickThrough;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            long ex = GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
            ex |= Win32.WS_EX_TOOLWINDOW;
            if (clickThrough)
                ex |= Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE;
            else
                ex &= ~(Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE);
            SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        }
        catch { }
    }

    private void BuildAuroraBrushes(bool finalizing)
    {
        GradientStopCollection stops = finalizing
            ? new GradientStopCollection
            {
                new(WpfColor.FromArgb(228, 16, 185, 129), 0.00),
                new(WpfColor.FromArgb(228, 6, 182, 212), 0.35),
                new(WpfColor.FromArgb(228, 52, 211, 153), 0.70),
                new(WpfColor.FromArgb(228, 16, 185, 129), 1.00),
            }
            : new GradientStopCollection
            {
                new(WpfColor.FromArgb(208, 52, 211, 153), 0.00),  // fresh mint emerald
                new(WpfColor.FromArgb(208, 45, 212, 191), 0.25),  // healthy aqua teal
                new(WpfColor.FromArgb(208, 56, 189, 248), 0.50),  // clean sky cyan
                new(WpfColor.FromArgb(196, 129, 140, 248), 0.76), // soft periwinkle mist
                new(WpfColor.FromArgb(208, 52, 211, 153), 1.00),  // seamless loop
            };

        _rimBrush = new LinearGradientBrush(stops, new WpfPoint(0, 0), new WpfPoint(1, 1))
        {
            RelativeTransform = _auroraRotate
        };
        _glowBrush = new LinearGradientBrush(stops.Clone(), new WpfPoint(0, 0), new WpfPoint(1, 1))
        {
            RelativeTransform = _glowRotate
        };

        _rimBorder.BorderBrush = _rimBrush;
        _outerGlowBorder.BorderBrush = _glowBrush;

        var accent = finalizing
            ? WpfColor.FromRgb(6, 182, 212)
            : WpfColor.FromRgb(16, 185, 129);
        _waveHalo.Fill = new SolidColorBrush(WpfColor.FromArgb(_style == BridgeStyle.DarkGlass ? (byte)42 : (byte)28, accent.R, accent.G, accent.B));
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

    private void StopTransitionAnimations()
    {
        _capsuleStack.BeginAnimation(OpacityProperty, null);
        _capsuleTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        _capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        BeginAnimation(OpacityProperty, null);
    }

    public void ApplyStyle(BridgeStyle style, bool resetOpacity = true)
    {
        _style = style;
        if (style == BridgeStyle.DarkGlass)
        {
            Width = OuterWindowWidthDip;
            Height = OuterWindowHeightDip;
            _capsuleStack.Visibility = Visibility.Visible;
            _surfaceBorder.Background = new LinearGradientBrush(
                WpfColor.FromArgb(180, 26, 32, 44),
                WpfColor.FromArgb(162, 16, 21, 30),
                90.0);
            _innerSheenBorder.BorderBrush = new LinearGradientBrush(
                WpfColor.FromArgb(62, 255, 255, 255),
                WpfColor.FromArgb(16, 255, 255, 255),
                90.0);
            _textBox.Foreground = new SolidColorBrush(WpfColor.FromRgb(248, 250, 252));
            _outerGlowBorder.Opacity = 0.34;
            _shadowEffect.Opacity = 0.28;
            Opacity = 1.0;
            if (resetOpacity) _capsuleStack.Opacity = 1.0;
        }
        else if (style == BridgeStyle.Hidden)
        {
            Width = 4;
            Height = 4;
            // Keep visual tree Visible so _textBox stays TSF-focusable; near-zero opacity is invisible to the eye
            _capsuleStack.Visibility = Visibility.Visible;
            _capsuleStack.Opacity = 1.0;
            Opacity = 0.004;
        }
        else // LightGlass (default)
        {
            Width = OuterWindowWidthDip;
            Height = OuterWindowHeightDip;
            _capsuleStack.Visibility = Visibility.Visible;
            _surfaceBorder.Background = new LinearGradientBrush(
                WpfColor.FromArgb(188, 255, 255, 255),
                WpfColor.FromArgb(164, 244, 249, 255),
                90.0);
            _innerSheenBorder.BorderBrush = new LinearGradientBrush(
                WpfColor.FromArgb(204, 255, 255, 255),
                WpfColor.FromArgb(72, 255, 255, 255),
                90.0);
            _textBox.Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42));
            _outerGlowBorder.Opacity = 0.24;
            _shadowEffect.Opacity = 0.12;
            Opacity = 1.0;
            if (resetOpacity) _capsuleStack.Opacity = 1.0;
        }

        BuildAuroraBrushes(_isFinalizing);
    }

    public void OpenForRemote(IntPtr remoteHwnd, string targetTitle, BridgeStyle style)
    {
        _visualGen++;
        StopTransitionAnimations();
        StopAnimations();

        _remoteHwnd = remoteHwnd;
        _isFinalizing = false;
        _weTypeSeenActive = false;
        _weTypeHiddenSinceTick = 0;
        _clipSeqAtOpen = Win32.GetClipboardSequenceNumber();
        _lastTextChangeTick = Environment.TickCount64;
        IsSessionOpen = true;

        ApplyStyle(style, resetOpacity: false);
        _textBox.Clear();

        if (_style != BridgeStyle.Hidden)
        {
            // Prime transparent + lowered state BEFORE Show() so the first rendered GPU frame never flashes!
            _capsuleStack.Opacity = 0.0;
            _capsuleTranslate.Y = 8.0;
            _capsuleScale.ScaleX = 0.96;
            _capsuleScale.ScaleY = 0.96;
        }

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        SetFadeOutWindowFlags(clickThrough: false);
        PositionOnRemoteMonitor(remoteHwnd);

        if (!IsVisible)
            Show();

        if (_style != BridgeStyle.Hidden)
        {
            var dur = TimeSpan.FromMilliseconds(190);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            _capsuleStack.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
            _capsuleTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, 0.0, dur) { EasingFunction = ease });
            _capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            _capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            StartAnimations(fast: false);
        }

        Win32.ForceForeground(hwnd);
        Activate();
        _textBox.Focus();
        Keyboard.Focus(_textBox);
        _textBox.CaretIndex = _textBox.Text.Length;
    }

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

    /// <summary>
    /// Configures sample state for offscreen high-DPI visual QA rendering.
    /// </summary>
    public (FrameworkElement Root, FrameworkElement Capsule) PreparePreview(string sampleText, BridgeStyle style, double angleDeg = 28)
    {
        _visualGen++;
        _isFinalizing = false;
        StopTransitionAnimations();
        StopAnimations();
        ApplyStyle(style, resetOpacity: true);
        _capsuleStack.Opacity = 1.0;
        _capsuleTranslate.Y = 0;
        _capsuleScale.ScaleX = 1.0;
        _capsuleScale.ScaleY = 1.0;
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

        BeginFadeOutAndHandBackFocus(target);

        if (!string.IsNullOrEmpty(finalText))
            TextReadyForRemote?.Invoke(target, finalText);
        else
            SessionCancelled?.Invoke(target);
    }

    public void CancelAndRestore()
    {
        if (!IsSessionOpen) return;
        IntPtr target = _remoteHwnd;
        BeginFadeOutAndHandBackFocus(target);
        SessionCancelled?.Invoke(target);
    }

    /// <summary>
    /// Hands foreground focus directly back to the remote window BEFORE hiding, then
    /// dissolves the frozen capsule smoothly over 180ms so Windows never hits a focus
    /// vacuum or flashes underlying windows / taskbar over the maximized remote stream.
    /// </summary>
    private void BeginFadeOutAndHandBackFocus(IntPtr target)
    {
        IsSessionOpen = false;
        _isFinalizing = false;

        // Become click-through immediately so user interaction flows straight to the remote window
        SetFadeOutWindowFlags(clickThrough: true);

        // Hand foreground focus directly while our window is still visible & foreground
        if (target != IntPtr.Zero && Win32.IsWindow(target))
            Win32.RestoreForegroundSmoothly(target);

        int gen = ++_visualGen;

        if (_style == BridgeStyle.Hidden || !IsVisible)
        {
            StopTransitionAnimations();
            StopAnimations();
            _textBox.Clear();
            if (IsVisible)
                Hide();
            return;
        }

        double curOpacity = _capsuleStack.Opacity;
        double curY = _capsuleTranslate.Y;
        double curScale = _capsuleScale.ScaleX;
        StopTransitionAnimations();
        _capsuleStack.Opacity = curOpacity;
        _capsuleTranslate.Y = curY;
        _capsuleScale.ScaleX = curScale;
        _capsuleScale.ScaleY = curScale;

        var dur = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        var fadeOut = new DoubleAnimation(curOpacity, 0.0, dur) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (gen != _visualGen || _disposed) return;
            StopAnimations();
            StopTransitionAnimations();
            _capsuleStack.Opacity = 0.0;
            _capsuleTranslate.Y = 0;
            _capsuleScale.ScaleX = 1.0;
            _capsuleScale.ScaleY = 1.0;
            _textBox.Clear();
            if (IsVisible)
                Hide();
        };

        _capsuleStack.BeginAnimation(OpacityProperty, fadeOut);
        _capsuleTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(curY, 6.0, dur) { EasingFunction = ease });
        _capsuleScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(curScale, 0.97, dur) { EasingFunction = ease });
        _capsuleScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(curScale, 0.97, dur) { EasingFunction = ease });
    }

    private void PositionOnRemoteMonitor(IntPtr remoteHwnd)
    {
        IntPtr monitor = Win32.MonitorFromWindow(remoteHwnd, Win32.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };

        double scaleX = 1.0, scaleY = 1.0;
        if (monitor != IntPtr.Zero && Win32.TryGetMonitorDpi(monitor, out uint dpiX, out uint dpiY))
        {
            scaleX = dpiX / 96.0;
            scaleY = dpiY / 96.0;
        }
        else
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget is not null)
            {
                scaleX = src.CompositionTarget.TransformToDevice.M11;
                scaleY = src.CompositionTarget.TransformToDevice.M22;
            }
        }

        double workLeft, workTop, workWidth, workHeight;
        if (monitor != IntPtr.Zero && Win32.GetMonitorInfo(monitor, ref mi))
        {
            workLeft = mi.rcWork.Left / scaleX;
            workTop = mi.rcWork.Top / scaleY;
            workWidth = (mi.rcWork.Right - mi.rcWork.Left) / scaleX;
            workHeight = (mi.rcWork.Bottom - mi.rcWork.Top) / scaleY;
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
        double centeredLeft = workLeft + (workWidth - OuterWindowWidthDip) / 2.0;
        Left = Math.Clamp(centeredLeft, workLeft + 8, Math.Max(workLeft + 8, workLeft + workWidth - OuterWindowWidthDip - 8));
        Top = Math.Max(workTop + 4, outerTop);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _visualGen++;
        StopTransitionAnimations();
        StopAnimations();
        try { Close(); } catch { }
    }
}
