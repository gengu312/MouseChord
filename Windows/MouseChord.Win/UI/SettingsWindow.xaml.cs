using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Win32SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using MouseChord.Win.App;
using MouseChord.Win.Core;

namespace MouseChord.Win.UI;

public partial class SettingsWindow : Window
{
    private readonly Controller _controller;
    private bool _syncing;

    public SettingsWindow(Controller controller)
    {
        _controller = controller;
        _syncing = true;
        InitializeComponent();
        _syncing = false;

        LoadBrandIcon();
        _controller.PropertyChanged += Controller_PropertyChanged;
        _controller.DetectWeTypeShortcuts();
        SyncFromController();
    }

    private void LoadBrandIcon()
    {
        try
        {
            var pngUri = new Uri("pack://application:,,,/Assets/MouseChord.png", UriKind.Absolute);
            AppLogo.Source = new BitmapImage(pngUri);
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "MouseChord.ico");
            if (File.Exists(icoPath))
                Icon = new BitmapImage(new Uri(icoPath, UriKind.Absolute));
        }
        catch { }
    }

    public void SelectPage(int index)
    {
        switch (index)
        {
            case 0: NavVoice.IsChecked = true; break;
            case 1: NavSound.IsChecked = true; break;
            case 2: NavUu.IsChecked = true; break;
            default: NavGeneral.IsChecked = true; break;
        }
        UpdatePageVisibility();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdatePageVisibility();
    }

    private void UpdatePageVisibility()
    {
        PageVoice.Visibility = NavVoice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSound.Visibility = NavSound.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageUu.Visibility = NavUu.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageGeneral.Visibility = NavGeneral.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        PageTitle.Text = NavVoice.IsChecked == true ? "语音触发"
            : NavSound.IsChecked == true ? "声音与静音"
            : NavUu.IsChecked == true ? "UU 远程透传"
            : "通用与启动";
    }

    private void Controller_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(SyncStatusAndFooter);
    }

    public void SyncFromController()
    {
        _syncing = true;
        try
        {
            var d = _controller.Draft;
            ChkRightAlt.IsChecked = d.EnableRightAlt;
            ChkMiddleBtn.IsChecked = d.EnableMiddleButton;
            ChkAnyKeyStop.IsChecked = d.AnyKeyStopsHandsFree;

            SelectComboByTag(CmbVoiceMode, d.Mode.ToString());
            SldThreshold.Value = Math.Clamp(d.ThresholdMs, 100, 1000);
            TxtThresholdVal.Text = $"{d.ThresholdMs} ms";
            TxtClickChord.Text = d.ClickChord;
            TxtHoldChord.Text = d.HoldChord;

            ChkAutoMute.IsChecked = d.MuteWhileRecording;
            SelectComboByTag(CmbSoundStyle, d.SoundStyle.ToString());
            int volPct = (int)Math.Round(d.CueVolume * 100);
            SldCueVolume.Value = volPct;
            TxtCueVolumeVal.Text = $"{volPct}%";
            ChkPlayStart.IsChecked = d.PlayStartSound;
            ChkPlayEnd.IsChecked = d.PlayEndSound;

            ChkUuBridge.IsChecked = d.EnableUuMacBridge;
            SelectComboByTag(CmbBridgeStyle, d.UuBridgeStyle.ToString());
            ChkUuCtrlV.IsChecked = d.EnableUuCtrlVToCmdV;
            SldUuPasteDelay.Value = Math.Clamp(d.UuPasteDelayMs, 60, 500);
            TxtUuPasteDelayVal.Text = $"{d.UuPasteDelayMs} ms";
            SldUuSettleDelay.Value = Math.Clamp(d.UuSettleDelayMs, 60, 500);
            TxtUuSettleDelayVal.Text = $"{d.UuSettleDelayMs} ms";

            ChkAutostart.IsChecked = _controller.AutostartEnabled;
            ChkHideTray.IsChecked = d.HideTrayIcon;
        }
        finally
        {
            _syncing = false;
        }
        SyncStatusAndFooter();
    }

    private void SyncStatusAndFooter()
    {
        SidebarStatus.Text = _controller.StatusText;
        StatusDot.Fill = _controller.Listening && !_controller.Paused
            ? new SolidColorBrush(MediaColor.FromRgb(34, 197, 94))
            : new SolidColorBrush(MediaColor.FromRgb(245, 158, 11));
        PauseButton.Content = _controller.Paused ? "恢复接管" : "暂停接管";
        TxtWeTypeDetected.Text = _controller.WeTypeInfoText;
        TxtMuteLiveStatus.Text = $"状态：{_controller.MuteStatusText}";
        TxtUuLiveStatus.Text = _controller.UuStatusText;
        ChkAutostart.IsChecked = _controller.AutostartEnabled;

        bool changed = _controller.HasUnsavedChanges;
        RevertButton.IsEnabled = changed;
        FooterMessage.Text = string.IsNullOrEmpty(_controller.MessageText) && changed
            ? "有未保存的更改"
            : _controller.MessageText;
    }

    private void ApplyControlsToDraft()
    {
        if (_syncing || !IsLoaded || _controller is null) return;
        var d = _controller.Draft;
        d.EnableRightAlt = ChkRightAlt.IsChecked == true;
        d.EnableMiddleButton = ChkMiddleBtn.IsChecked == true;
        d.AnyKeyStopsHandsFree = ChkAnyKeyStop.IsChecked == true;

        if (CmbVoiceMode.SelectedItem is ComboBoxItem mi && Enum.TryParse<VoiceMode>(mi.Tag?.ToString(), out var vm))
            d.Mode = vm;
        d.ThresholdMs = (int)Math.Round(SldThreshold.Value);
        d.ClickChord = TxtClickChord.Text.Trim();
        d.HoldChord = TxtHoldChord.Text.Trim();

        d.MuteWhileRecording = ChkAutoMute.IsChecked == true;
        if (CmbSoundStyle.SelectedItem is ComboBoxItem si && Enum.TryParse<SoundStyle>(si.Tag?.ToString(), out var ss))
            d.SoundStyle = ss;
        d.CueVolume = Math.Round(SldCueVolume.Value) / 100.0;
        d.PlayStartSound = ChkPlayStart.IsChecked == true;
        d.PlayEndSound = ChkPlayEnd.IsChecked == true;

        d.EnableUuMacBridge = ChkUuBridge.IsChecked == true;
        if (CmbBridgeStyle.SelectedItem is ComboBoxItem bi && Enum.TryParse<BridgeStyle>(bi.Tag?.ToString(), out var bs))
            d.UuBridgeStyle = bs;
        d.EnableUuCtrlVToCmdV = ChkUuCtrlV.IsChecked == true;
        d.UuPasteDelayMs = (int)Math.Round(SldUuPasteDelay.Value);
        d.UuSettleDelayMs = (int)Math.Round(SldUuSettleDelay.Value);
        d.HideTrayIcon = ChkHideTray.IsChecked == true;

        _controller.SetMessage("");
        _controller.NotifyDraftChanged();
        SyncStatusAndFooter();
    }

    private void DraftControl_Changed(object sender, RoutedEventArgs e) => ApplyControlsToDraft();
    private void DraftControl_Changed(object sender, SelectionChangedEventArgs e) => ApplyControlsToDraft();
    private void DraftControl_Changed(object sender, TextChangedEventArgs e) => ApplyControlsToDraft();

    private void SldThreshold_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtThresholdVal is not null) TxtThresholdVal.Text = $"{(int)Math.Round(e.NewValue)} ms";
        ApplyControlsToDraft();
    }

    private void SldCueVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtCueVolumeVal is not null) TxtCueVolumeVal.Text = $"{(int)Math.Round(e.NewValue)}%";
        ApplyControlsToDraft();
    }

    private void SldUuPasteDelay_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtUuPasteDelayVal is not null) TxtUuPasteDelayVal.Text = $"{(int)Math.Round(e.NewValue)} ms";
        ApplyControlsToDraft();
    }

    private void SldUuSettleDelay_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtUuSettleDelayVal is not null) TxtUuSettleDelayVal.Text = $"{(int)Math.Round(e.NewValue)} ms";
        ApplyControlsToDraft();
    }

    private void DetectWeType_Click(object sender, RoutedEventArgs e)
    {
        _controller.ApplyDetectedWeTypeShortcuts();
        SyncFromController();
    }

    private void PreviewStart_Click(object sender, RoutedEventArgs e) => _controller.PreviewCue(CueKind.Start);
    private void PreviewEnd_Click(object sender, RoutedEventArgs e) => _controller.PreviewCue(CueKind.End);

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyControlsToDraft();
        _controller.SaveDraft();
        SyncStatusAndFooter();
    }

    private void RevertButton_Click(object sender, RoutedEventArgs e)
    {
        _controller.RevertDraft();
        SyncFromController();
    }

    private void ChkAutostart_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _controller.SetAutostart(ChkAutostart.IsChecked == true);
        SyncStatusAndFooter();
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        _controller.TogglePause();
        SyncStatusAndFooter();
    }

    private void QuitButton_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Application.Current.Shutdown();
    }

    private void ImportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Win32OpenFileDialog
        {
            Title = "导入 MouseChord 配置",
            Filter = "JSON 配置文件 (*.json)|*.json"
        };
        if (dlg.ShowDialog(this) == true && _controller.ImportConfig(dlg.FileName))
            SyncFromController();
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Win32SaveFileDialog
        {
            Title = "导出 MouseChord 配置",
            Filter = "JSON 配置文件 (*.json)|*.json",
            FileName = "mousechord-config.json"
        };
        if (dlg.ShowDialog(this) == true)
            _controller.ExportConfig(dlg.FileName);
    }

    private void OpenLogDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = _controller.LogDirectory;
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private static void SelectComboByTag(WpfComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Hide instead of closing so MouseChord keeps running silently in background
        e.Cancel = true;
        Hide();
    }

    public void DisposeBindings()
    {
        _controller.PropertyChanged -= Controller_PropertyChanged;
    }
}
