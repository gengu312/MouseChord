using System.Diagnostics;
using MouseChord.Win.Core;

namespace MouseChord.Win.Native;

public readonly record struct WeTypeStatus(
    bool ProcessRunning,
    RecordingInputState MicState,
    bool VoiceWindowVisible,
    IReadOnlySet<uint> Pids);

public sealed class WeTypeMonitor
{
    private readonly WasapiAudio _audio;
    private HashSet<uint> _cachedPids = [];
    private IntPtr _cachedVoiceHwnd;
    private long _lastPidRefreshTick;

    public WeTypeMonitor(WasapiAudio audio)
    {
        _audio = audio;
    }

    public WeTypeStatus Poll()
    {
        long now = Environment.TickCount64;
        if (now - _lastPidRefreshTick >= 1500 || _cachedPids.Count == 0)
        {
            RefreshPids();
            _lastPidRefreshTick = now;
        }

        if (_cachedPids.Count == 0)
        {
            _cachedVoiceHwnd = IntPtr.Zero;
            return new WeTypeStatus(false, RecordingInputState.Unavailable, false, _cachedPids);
        }

        var mic = _audio.QueryCaptureState(_cachedPids);
        bool voiceVis = CheckVoiceWindowVisible();
        return new WeTypeStatus(true, mic, voiceVis, _cachedPids);
    }

    public bool IsClipboardOwnedByWeType()
    {
        IntPtr owner = Win32.GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        Win32.GetWindowThreadProcessId(owner, out uint pid);
        return _cachedPids.Contains(pid);
    }

    private void RefreshPids()
    {
        var next = new HashSet<uint>();
        foreach (var name in new[] { "wetype_update", "wetype_server", "wetype_renderer" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    using (p) next.Add((uint)p.Id);
                }
            }
            catch
            {
                // Ignore transient process enumeration errors
            }
        }
        _cachedPids = next;
    }

    private bool CheckVoiceWindowVisible()
    {
        if (_cachedVoiceHwnd != IntPtr.Zero && Win32.IsWindow(_cachedVoiceHwnd))
        {
            Win32.GetWindowThreadProcessId(_cachedVoiceHwnd, out uint ownerPid);
            if (_cachedPids.Contains(ownerPid))
                return Win32.IsWindowVisible(_cachedVoiceHwnd);
        }

        _cachedVoiceHwnd = IntPtr.Zero;
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (!_cachedPids.Contains(pid)) return true;
            var title = Win32.GetWindowTitleText(h);
            if (title == "语音输入")
            {
                var cls = Win32.GetWindowClassText(h);
                if (cls.StartsWith("wetype.", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedVoiceHwnd = h;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        return _cachedVoiceHwnd != IntPtr.Zero && Win32.IsWindowVisible(_cachedVoiceHwnd);
    }
}
