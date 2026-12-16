using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Threading;
using MouseChord.Win.Core;
using MouseChord.Win.Native;
using MouseChord.Win.UI;

namespace MouseChord.Win.App;

public sealed class Controller : INotifyPropertyChanged, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly string _configPath;
    private readonly string _logPath;
    private readonly InputHooks _hooks = new();
    private readonly KeyEmitter _emitter = new();
    private readonly CuePlayer _cues = new();
    private readonly WasapiAudio _audio = new();
    private readonly WeTypeMonitor _weTypeMonitor;
    private readonly MuteSession _muteSession = new();
    private readonly UuDeviceDiscovery _uuDiscovery = new();
    private readonly VoiceBridgeForm _bridgeForm;
    private readonly TrayManager _tray;
    private readonly DispatcherTimer _tickTimer;
    private readonly DispatcherTimer _discoveryTimer;

    private Config _saved = new();
    private Config _draft = new();
    private VoiceRouter _router;

    private bool _paused;
    private bool _wasWeTypeActive;
    private long _lastWeTypeActiveTick;
    private long _muteStopSuppressUntilTick;
    private IntPtr _lastMacHwnd;
    private IntPtr _lastForegroundHwnd;
    private long _lastHookRefreshTick;
    private bool _suppressVKeyUp;
    private bool _disposed;

    private string _statusText = "初始化中…";
    private string _muteStatusText = "未启动";
    private string _weTypeInfoText = "正在检测微信输入法…";
    private string _uuStatusText = "等待 UU 远程…";
    private string _messageText = "";
    private bool _autostartEnabled;
    private bool _listening;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? OpenSettingsRequested;
    public event Action? QuitRequested;

    public Config Draft => _draft;
    public Config Saved => _saved;
    public bool Paused => _paused;
    public bool Listening => _listening;
    public bool HasUnsavedChanges => !_draft.Equals(_saved);
    public string StatusText => _statusText;
    public string MuteStatusText => _muteStatusText;
    public string WeTypeInfoText => _weTypeInfoText;
    public string UuStatusText => _uuStatusText;
    public string MessageText => _messageText;
    public bool AutostartEnabled => _autostartEnabled;
    public string LogDirectory => Path.GetDirectoryName(_logPath) ?? "";

    public Controller(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _configPath = Config.DefaultConfigPath;
        _logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MouseChord", "mousechord.log");

        LoadConfig();
        _router = new VoiceRouter(_saved);
        _weTypeMonitor = new WeTypeMonitor(_audio);

        _bridgeForm = new VoiceBridgeForm();
        _bridgeForm.TextReadyForRemote += OnBridgeTextReady;
        _bridgeForm.SessionCancelled += OnBridgeCancelled;

        _tray = new TrayManager();
        _tray.OpenSettingsRequested += () => OpenSettingsRequested?.Invoke();
        _tray.TogglePauseRequested += TogglePause;
        _tray.ToggleAutoMuteRequested += QuickToggleAutoMute;
        _tray.ToggleUuBridgeRequested += QuickToggleUuBridge;
        _tray.QuitRequested += () => QuitRequested?.Invoke();

        _hooks.OnKeyEvent = HandleKeyEvent;
        _hooks.OnMiddleButtonEvent = HandleMiddleButtonEvent;

        _autostartEnabled = AutostartManager.IsEnabled();

        _tickTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _tickTimer.Tick += (_, _) => OnFastTick();

        _discoveryTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _discoveryTimer.Tick += (_, _) => OnDiscoveryTick();

        ApplyRuntimeState();
        _uuDiscovery.TickDiscovery();
        _tickTimer.Start();
        _discoveryTimer.Start();
        Trace($"started kbd={_hooks.KeyboardHookActive} mouse={_hooks.MouseHookActive}");
    }

    private void LoadConfig()
    {
        if (File.Exists(_configPath))
        {
            try
            {
                _saved = Config.Read(_configPath);
            }
            catch (Exception ex)
            {
                _saved = new Config();
                _messageText = $"配置读取失败，已回退默认：{ex.Message}";
            }
        }
        else
        {
            _saved = new Config();
            var wt = WeTypeSharedDataReader.TryReadLocal();
            if (wt is not null)
            {
                try
                {
                    _ = new Chord(wt.Hold);
                    _ = new Chord(wt.Click);
                    _saved.HoldChord = wt.Hold;
                    _saved.ClickChord = wt.Click;
                }
                catch { }
            }
            try { _saved.Write(_configPath); } catch { }
        }
        _draft = _saved.Clone();
    }

    public WeTypeShortcuts? DetectWeTypeShortcuts()
    {
        var wt = WeTypeSharedDataReader.TryReadLocal();
        _weTypeInfoText = wt is not null
            ? $"已从本机微信输入法识别：单击 {wt.Click} · 按住 {wt.Hold}"
            : "未读取到本机微信输入法配置，使用当前手动快捷键";
        Notify(nameof(WeTypeInfoText));
        return wt;
    }

    public void ApplyDetectedWeTypeShortcuts()
    {
        var wt = DetectWeTypeShortcuts();
        if (wt is null) return;
        _draft.ClickChord = wt.Click;
        _draft.HoldChord = wt.Hold;
        NotifyDraftChanged();
        SetMessage("已填入微信输入法当前快捷键，点击「保存并应用」生效。");
    }

    public void PreviewCue(CueKind cue)
    {
        _cues.Play(cue, _draft.SoundStyle, _draft.CueVolume);
    }

    public bool SaveDraft()
    {
        try
        {
            _draft.Validate();
            _draft.Write(_configPath);
            _saved = _draft.Clone();
            _router.UpdateConfig(_saved);
            ApplyRuntimeState();
            SetMessage("设置已保存并生效。");
            NotifyDraftChanged();
            Trace("config saved");
            return true;
        }
        catch (Exception ex)
        {
            SetMessage(ex.Message);
            return false;
        }
    }

    public void RevertDraft()
    {
        _draft = _saved.Clone();
        NotifyDraftChanged();
        SetMessage("已还原未保存的修改。");
    }

    public bool ImportConfig(string filePath)
    {
        try
        {
            var imported = Config.Read(filePath);
            _draft = imported;
            NotifyDraftChanged();
            SetMessage("已导入配置，点击「保存并应用」生效。");
            return true;
        }
        catch (Exception ex)
        {
            SetMessage($"导入失败：{ex.Message}");
            return false;
        }
    }

    public bool ExportConfig(string filePath)
    {
        try
        {
            _draft.Write(filePath);
            SetMessage("配置已导出。");
            return true;
        }
        catch (Exception ex)
        {
            SetMessage($"导出失败：{ex.Message}");
            return false;
        }
    }

    public void SetAutostart(bool enable)
    {
        bool ok = AutostartManager.SetEnabled(enable);
        _autostartEnabled = AutostartManager.IsEnabled();
        Notify(nameof(AutostartEnabled));
        SetMessage(ok
            ? (_autostartEnabled ? "已开启登录自动启动。" : "已关闭登录自动启动。")
            : "调整开机自启失败，请检查系统计划任务权限。");
    }

    public void TogglePause()
    {
        _paused = !_paused;
        if (_paused)
        {
            ExecuteActions(_router.ForceReset());
            _emitter.ForceReleaseAll();
            _muteSession.RestoreAll(NowSec(), _audio);
        }
        ApplyRuntimeState();
        Trace(_paused ? "paused" : "resumed");
    }

    public void HandleSystemSleepOrLock()
    {
        ExecuteActions(_router.ForceReset());
        _emitter.ForceReleaseAll();
        _muteSession.RestoreAll(NowSec(), _audio);
        Trace("system lock/suspend reset");
    }

    private void QuickToggleAutoMute()
    {
        _saved.MuteWhileRecording = !_saved.MuteWhileRecording;
        _draft.MuteWhileRecording = _saved.MuteWhileRecording;
        try { _saved.Write(_configPath); } catch { }
        if (!_saved.MuteWhileRecording)
            _muteSession.RestoreAll(NowSec(), _audio);
        ApplyRuntimeState();
        NotifyDraftChanged();
    }

    private void QuickToggleUuBridge()
    {
        _saved.EnableUuMacBridge = !_saved.EnableUuMacBridge;
        _draft.EnableUuMacBridge = _saved.EnableUuMacBridge;
        try { _saved.Write(_configPath); } catch { }
        _router.UpdateConfig(_saved);
        ApplyRuntimeState();
        NotifyDraftChanged();
    }

    private void ApplyRuntimeState()
    {
        bool needKbd = !_paused && (_saved.EnableRightAlt || _saved.EnableUuCtrlVToCmdV || _saved.EnableMiddleButton);
        bool needMouse = !_paused && _saved.EnableMiddleButton;
        _hooks.Install(needKbd, needMouse);
        _listening = !_paused && (_hooks.KeyboardHookActive || _hooks.MouseHookActive);

        UpdateStatusLabels();
    }

    private bool HandleKeyEvent(ushort vk, bool isDown, bool injected)
    {
        if (_paused) return false;

        // Right Alt voice trigger (physical key only)
        if (vk == Win32.VK_RMENU && !injected && _saved.EnableRightAlt)
        {
            long now = Environment.TickCount64;
            if (isDown)
            {
                var macWin = _uuDiscovery.GetActiveMacWindow();
                var prevState = _router.State;
                var (swallow, actions) = _router.OnTriggerDown(TriggerKind.RightAlt, now, macWin is not null);
                var st = _router.State;
                // Reclaim keyboard hook chain head immediately on fresh Right Alt press so WeType's
                // GlobalKeyHook never sees physical Right Alt auto-repeat while holding.
                if (prevState == RouterState.Idle && st is RouterState.Pending or RouterState.Holding)
                {
                    _dispatcher.BeginInvoke(() =>
                    {
                        _hooks.RefreshPriority(keyboard: true, mouse: false);
                        _lastHookRefreshTick = Environment.TickCount64;
                        Trace($"trigger RAlt down mac={macWin is not null} state={st}");
                    });
                }
                if (actions.Count > 0)
                    DispatchActions(actions, macWin);
                return swallow;
            }
            else
            {
                var (swallow, actions) = _router.OnTriggerUp(TriggerKind.RightAlt, now);
                if (actions.Count > 0)
                    DispatchActions(actions, null);
                return swallow;
            }
        }

        // Manual Ctrl+V -> Alt+V inside UU Remote macOS window (replaces UU-MacMini-Paste.ahk)
        if (vk == Win32.VK_V && _saved.EnableUuCtrlVToCmdV && !_bridgeForm.IsSessionOpen)
        {
            if (isDown)
            {
                bool ctrl = Win32.IsKeyDown(Win32.VK_LCONTROL) || Win32.IsKeyDown(Win32.VK_RCONTROL);
                bool otherMod = Win32.IsKeyDown(Win32.VK_LMENU) || Win32.IsKeyDown(Win32.VK_RMENU)
                             || Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN)
                             || Win32.IsKeyDown(Win32.VK_LSHIFT) || Win32.IsKeyDown(Win32.VK_RSHIFT);
                if (ctrl && !otherMod)
                {
                    var macWin = _uuDiscovery.GetActiveMacWindow();
                    if (macWin is { } target)
                    {
                        _suppressVKeyUp = true;
                        int delay = _saved.UuPasteDelayMs;
                        Trace($"ctrl-v intercepted on {target.Title}");
                        _ = Task.Run(() => ForwardCtrlVAsAltV(target.Hwnd, delay));
                        return true;
                    }
                }
            }
            else if (_suppressVKeyUp)
            {
                _suppressVKeyUp = false;
                return true;
            }
        }

        // HandsFree any-key-stop or Esc cancel (physical keys only)
        if (!injected && _router.State is RouterState.HandsFree or RouterState.Pending)
        {
            if (isDown)
            {
                bool isMod = Win32.IsModifierVk(vk);
                var (swallow, actions) = _router.OnOtherKeyDown(vk, isMod, Environment.TickCount64);
                if (actions.Count > 0)
                    DispatchActions(actions, null);
                return swallow;
            }
            else
            {
                return _router.OnOtherKeyUp(vk);
            }
        }

        return false;
    }

    private bool HandleMiddleButtonEvent(bool isDown)
    {
        if (_paused || !_saved.EnableMiddleButton) return false;
        long now = Environment.TickCount64;
        if (isDown)
        {
            var macWin = _uuDiscovery.GetActiveMacWindow();
            var (swallow, actions) = _router.OnTriggerDown(TriggerKind.MiddleButton, now, macWin is not null);
            var st = _router.State;
            _dispatcher.BeginInvoke(() => Trace($"trigger MButton down mac={macWin is not null} state={st}"));
            if (actions.Count > 0)
                DispatchActions(actions, macWin);
            return swallow;
        }
        else
        {
            var (swallow, actions) = _router.OnTriggerUp(TriggerKind.MiddleButton, now);
            if (actions.Count > 0)
                DispatchActions(actions, null);
            return swallow;
        }
    }

    private void DispatchActions(List<RouterAction> actions, ActiveRemoteWindow? macWin)
    {
        // Always execute outside the low-level hook callback so hooks stay < 1ms!
        _dispatcher.BeginInvoke(() => ExecuteActions(actions, macWin));
    }

    private void ExecuteActions(List<RouterAction> actions, ActiveRemoteWindow? macWin = null)
    {
        if (actions.Count == 0) return;

        bool openedBridge = false;
        foreach (var act in actions)
        {
            switch (act.Kind)
            {
                case RouterActionKind.OpenBridge:
                    var target = macWin ?? _uuDiscovery.GetActiveMacWindow();
                    if (target is { } t)
                    {
                        _lastMacHwnd = IntPtr.Zero;
                        _bridgeForm.OpenForRemote(t.Hwnd, t.Title, _saved.UuBridgeStyle);
                        openedBridge = true;
                        Trace($"bridge opened for {t.Title} style={_saved.UuBridgeStyle}");
                    }
                    break;

                case RouterActionKind.PlayStartCue:
                    _muteStopSuppressUntilTick = 0;
                    if (Cues.IsEnabled(CueKind.Start, _saved))
                    {
                        int totalMs = _cues.Play(
                            CueKind.Start, _saved.SoundStyle, _saved.CueVolume,
                            forceWakeup: false,
                            onCompleted: () =>
                            {
                                _dispatcher.BeginInvoke(() =>
                                {
                                    // Allow a brief 70ms DAC drain tail after PlaySync returns before auto-muting
                                    _muteSession.AllowStartSoundUntil = Math.Min(
                                        _muteSession.AllowStartSoundUntil,
                                        NowSec() + 0.07);
                                });
                            });
                        // Generous ceiling so MuteSession never mutes the speaker while Start cue is
                        // waking Realtek SST from D3 sleep or mid-playback.
                        _muteSession.AllowStartSoundUntil = NowSec() + (totalMs + 350) / 1000.0;
                        Trace($"cue start queued totalMs={totalMs}");
                    }
                    break;

                case RouterActionKind.PlayEndCue:
                    _muteStopSuppressUntilTick = Environment.TickCount64 + 1800;
                    bool wasMuted = _muteSession.NeedsRestore;
                    if (wasMuted)
                        _muteSession.RestoreAll(NowSec(), _audio);
                    if (Cues.IsEnabled(CueKind.End, _saved))
                    {
                        var style = _saved.SoundStyle;
                        var vol = _saved.CueVolume;
                        // Wait briefly after WASAPI unmute and force SST wake-up lead-in so short End cue is never clipped.
                        int unmuteSettleMs = wasMuted ? 90 : 0;
                        _ = Task.Run(async () =>
                        {
                            if (unmuteSettleMs > 0)
                                await Task.Delay(unmuteSettleMs);
                            _cues.Play(CueKind.End, style, vol, forceWakeup: wasMuted);
                        });
                        Trace($"cue end queued wasMuted={wasMuted}");
                    }
                    break;

                case RouterActionKind.TapClickChord:
                    if (act.Chord is { } clickChord)
                    {
                        bool clearRAlt = _router.LastTrigger == TriggerKind.RightAlt && !clickChord.HasAltKey;
                        int preDelay = openedBridge ? 35 : 0;
                        _ = Task.Run(() =>
                        {
                            if (preDelay > 0) Thread.Sleep(preDelay);
                            if (clearRAlt) _emitter.ClearModifierKey(Win32.VK_RMENU, extended: true);
                            _emitter.TapChord(clickChord);
                        });
                        Trace($"emit tap {clickChord.Normalized} clearRAlt={clearRAlt}");
                    }
                    break;

                case RouterActionKind.BeginHoldChord:
                    if (act.Chord is { } holdChord)
                    {
                        bool clearRAlt = (_router.ActiveTrigger ?? _router.LastTrigger) == TriggerKind.RightAlt && !holdChord.HasAltKey;
                        int preDelay = openedBridge ? 35 : 0;
                        _ = Task.Run(() =>
                        {
                            if (preDelay > 0) Thread.Sleep(preDelay);
                            if (clearRAlt) _emitter.ClearModifierKey(Win32.VK_RMENU, extended: true);
                            _emitter.BeginHold(holdChord);
                        });
                        Trace($"emit hold {holdChord.Normalized} clearRAlt={clearRAlt}");
                    }
                    break;

                case RouterActionKind.EndHoldChord:
                    _ = Task.Run(() => _emitter.EndHold());
                    Trace("emit end-hold");
                    break;

                case RouterActionKind.FinalizeBridge:
                    _bridgeForm.BeginFinalize();
                    break;

                case RouterActionKind.CancelBridge:
                    _muteStopSuppressUntilTick = Environment.TickCount64 + 1800;
                    if (_muteSession.NeedsRestore)
                        _muteSession.RestoreAll(NowSec(), _audio);
                    _bridgeForm.CancelAndRestore();
                    break;
            }
        }
    }

    private void OnFastTick()
    {
        if (_disposed) return;

        long nowMs = Environment.TickCount64;
        var timerActions = _router.OnTimerTick(nowMs);
        if (timerActions.Count > 0)
            ExecuteActions(timerActions, _uuDiscovery.GetActiveMacWindow());

        // Poll WeType audio capture & voice window state
        var wt = _weTypeMonitor.Poll();
        bool capturingNow = wt.MicState == RecordingInputState.Active;
        bool wtActiveNow = capturingNow || wt.VoiceWindowVisible;

        if (wtActiveNow)
        {
            _lastWeTypeActiveTick = nowMs;
            _router.OnWeTypeRecordingObserved(true);
        }
        else if (_wasWeTypeActive && nowMs - _lastWeTypeActiveTick >= 350)
        {
            var extActions = _router.OnWeTypeSessionEndedExternally();
            if (extActions.Count > 0)
                ExecuteActions(extActions);
            _wasWeTypeActive = false;
        }
        if (wtActiveNow) _wasWeTypeActive = true;

        // Recording auto-mute:
        // Only treat WeType capture as active while a real voice session is live (green voice pill visible
        // or router holding/hands-free) and outside the post-stop cooldown, so trailing WASAPI capture
        // teardown after stopping dictation can never re-mute the speaker.
        bool activeVoice = wt.VoiceWindowVisible || _router.State is RouterState.Holding or RouterState.HandsFree;
        var effectiveMic = (nowMs < _muteStopSuppressUntilTick || !activeVoice)
            ? RecordingInputState.Idle
            : wt.MicState;
        var prevMuteStatus = _muteSession.Status;
        _muteSession.Update(effectiveMic, !_paused && _saved.MuteWhileRecording, NowSec(), _audio);
        if (_muteSession.Status != prevMuteStatus)
        {
            _muteStatusText = MuteSession.Describe(_muteSession.Status);
            Notify(nameof(MuteStatusText));
        }

        // Bridge finalization poll
        if (_bridgeForm.IsSessionOpen)
        {
            _bridgeForm.PollFinalize(wt, _weTypeMonitor.IsClipboardOwnedByWeType(), _saved.UuSettleDelayMs);
        }
    }

    private void OnDiscoveryTick()
    {
        if (_disposed) return;

        _uuDiscovery.TickDiscovery();

        // Re-prioritize keyboard & mouse hooks above BOTH GameViewer.exe and WeType's
        // periodic GlobalKeyHook refresh timer whenever foreground changes or every 4s while idle,
        // across both local Windows apps and UU Remote windows.
        if (!_paused && _router.State == RouterState.Idle && !_bridgeForm.IsSessionOpen)
        {
            var activeMac = _uuDiscovery.GetActiveMacWindow();
            IntPtr macHwnd = activeMac?.Hwnd ?? IntPtr.Zero;
            IntPtr fgHwnd = Win32.GetForegroundWindow();
            long now = Environment.TickCount64;
            bool macFocusChanged = macHwnd != _lastMacHwnd;
            bool anyFocusChanged = fgHwnd != _lastForegroundHwnd;
            bool needPeriodic = now - _lastHookRefreshTick >= 4000;
            if (macFocusChanged || anyFocusChanged || needPeriodic)
            {
                bool needKbd = _saved.EnableRightAlt || _saved.EnableUuCtrlVToCmdV || _saved.EnableMiddleButton;
                bool needMouse = _saved.EnableMiddleButton;
                _hooks.RefreshPriority(needKbd, needMouse);
                _lastHookRefreshTick = now;
                if (macFocusChanged)
                    Trace(macHwnd != IntPtr.Zero
                        ? $"mac focus hook refreshed: {activeMac!.Value.Title}"
                        : "local focus hook refreshed");
            }
            _lastMacHwnd = macHwnd;
            _lastForegroundHwnd = fgHwnd;
        }

        UpdateUuStatusText();
    }

    private void OnBridgeTextReady(IntPtr remoteHwnd, string text)
    {
        int pasteDelay = _saved.UuPasteDelayMs;
        Trace($"bridge delivering {text.Length} chars to hwnd=0x{remoteHwnd:X}");

        _ = Task.Run(() =>
        {
            if (!Win32.TrySetClipboardText(text))
            {
                Trace("bridge clipboard write failed");
                Win32.RestoreForegroundSmoothly(remoteHwnd);
                return;
            }

            // Focus was already handed back smoothly before fade-out; only ensure if needed.
            if (Win32.GetForegroundWindow() != remoteHwnd)
                Win32.RestoreForegroundSmoothly(remoteHwnd);
            Thread.Sleep(pasteDelay);

            // Only paste if user hasn't manually switched away to another window!
            if (Win32.GetForegroundWindow() == remoteHwnd && !_paused)
            {
                _emitter.SendAltV();
                Trace("bridge alt-v sent");
            }
            else
            {
                Trace("bridge focus changed before paste; text kept in clipboard");
            }
        });
    }

    private void OnBridgeCancelled(IntPtr remoteHwnd)
    {
        Trace("bridge cancelled");
        if (remoteHwnd != IntPtr.Zero && Win32.IsWindow(remoteHwnd) && Win32.GetForegroundWindow() != remoteHwnd)
            Win32.RestoreForegroundSmoothly(remoteHwnd);
    }

    private void ForwardCtrlVAsAltV(IntPtr targetHwnd, int delayMs)
    {
        Thread.Sleep(delayMs);

        // Wait for physical Ctrl release so macOS doesn't see Control+Command+V
        long deadline = Environment.TickCount64 + 1000;
        while (Environment.TickCount64 < deadline)
        {
            if (!Win32.IsKeyDown(Win32.VK_LCONTROL) && !Win32.IsKeyDown(Win32.VK_RCONTROL))
                break;
            Thread.Sleep(15);
        }

        if (!_paused && Win32.GetForegroundWindow() == targetHwnd)
        {
            _emitter.SendAltV();
            Trace("manual ctrl-v -> alt-v sent");
        }
    }

    private void UpdateUuStatusText()
    {
        var titles = _uuDiscovery.MacTitles;
        string next = !_uuDiscovery.GameViewerRunning
            ? "未检测到运行中的 UU 远程"
            : titles.Count > 0
                ? $"已识别 {titles.Count} 台 macOS 设备：{string.Join("、", titles)}"
                : "UU 远程已运行，暂未发现 macOS 设备";
        if (next != _uuStatusText)
        {
            _uuStatusText = next;
            Notify(nameof(UuStatusText));
        }
    }

    private void UpdateStatusLabels()
    {
        string summary;
        if (_paused)
        {
            summary = "已暂停";
        }
        else
        {
            var active = new List<string>();
            if (_saved.EnableRightAlt) active.Add("右 Alt");
            if (_saved.EnableMiddleButton) active.Add("中键");
            if (_saved.EnableUuMacBridge) active.Add("UU 透传");
            summary = active.Count > 0 ? string.Join(" · ", active) + " 已启用" : "待机中";
        }

        _statusText = summary;
        _muteStatusText = MuteSession.Describe(_muteSession.Status);
        _tray.UpdateState(!_saved.HideTrayIcon, _paused, _saved.MuteWhileRecording, _saved.EnableUuMacBridge, summary);

        Notify(nameof(StatusText));
        Notify(nameof(MuteStatusText));
        Notify(nameof(Paused));
        Notify(nameof(Listening));
    }

    public void NotifyDraftChanged()
    {
        Notify(nameof(Draft));
        Notify(nameof(HasUnsavedChanges));
    }

    public void SetMessage(string msg)
    {
        _messageText = msg;
        Notify(nameof(MessageText));
    }

    private static double NowSec() => Environment.TickCount64 / 1000.0;

    private void Trace(string evt)
    {
        try
        {
            var dir = Path.GetDirectoryName(_logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(_logPath) && new FileInfo(_logPath).Length > 131_072)
                File.Delete(_logPath);
            File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {evt}\n", Encoding.UTF8);
        }
        catch { }
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tickTimer.Stop();
        _discoveryTimer.Stop();
        _hooks.Dispose();
        _emitter.ForceReleaseAll();
        _muteSession.RestoreAll(NowSec(), _audio);
        _bridgeForm.Dispose();
        _tray.Dispose();
        Trace("stopped");
    }
}
