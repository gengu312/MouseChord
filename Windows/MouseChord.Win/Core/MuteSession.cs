namespace MouseChord.Win.Core;

public interface IMuteOutput
{
    string? DefaultOutputId { get; }
    bool? IsMuted(string deviceId);
    bool SetMuted(bool muted, string deviceId);
}

public enum RecordingInputState
{
    Unavailable,
    Idle,
    Active
}

public enum MuteStatus
{
    Off,
    Unavailable,
    Idle,
    Starting,
    Muted,
    AlreadyMuted,
    Overridden,
    Unsupported,
    TimedOut,
    Restoring,
    Failed
}

/// <summary>
/// Faithful Windows port of MouseChord's macOS RecordingMute state machine:
/// protects already-muted state, user manual overrides during recording,
/// audio output device switching, start-sound deferral, and safe restore retries.
/// </summary>
public sealed class MuteSession
{
    private sealed class Change
    {
        public double Requested;
        public bool Confirmed;
        public double? RestoringSince;
        public double? LastRestore;
        public bool RestoreAccepted;
    }

    private readonly Dictionary<string, Change> _changes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MuteStatus> _untouched = new(StringComparer.Ordinal);
    private double? _started;
    private bool _restoreFailed;

    public MuteStatus Status { get; private set; } = MuteStatus.Off;
    public bool NeedsRestore => _changes.Count > 0;
    public double AllowStartSoundUntil { get; set; }

    public void Update(RecordingInputState input, bool enabled, double now, IMuteOutput output)
    {
        bool recording = enabled && input == RecordingInputState.Active;
        if (!recording)
        {
            _started = null;
            _untouched.Clear();
            if (!enabled) AllowStartSoundUntil = 0;
        }
        else if (_started is null)
        {
            _restoreFailed = false;
            _started = now;
        }

        bool expired = _started is double start && now - start >= 300.0;
        string? target = recording && !expired ? output.DefaultOutputId : null;

        foreach (var device in _changes.Keys.ToList())
        {
            if (device != target || _changes[device].RestoringSince is not null)
                Restore(device, now, output);
        }

        if (!recording)
        {
            if (NeedsRestore) Status = MuteStatus.Restoring;
            else if (_restoreFailed) Status = MuteStatus.Failed;
            else if (!enabled) Status = MuteStatus.Off;
            else Status = input == RecordingInputState.Idle ? MuteStatus.Idle : MuteStatus.Unavailable;
            return;
        }

        if (expired)
        {
            Status = MuteStatus.TimedOut;
            return;
        }

        if (target is null)
        {
            Status = MuteStatus.Unsupported;
            return;
        }

        if (_changes.TryGetValue(target, out var change))
        {
            if (change.RestoringSince is not null)
            {
                Status = MuteStatus.Restoring;
                return;
            }

            var muted = output.IsMuted(target);
            if (muted == true)
            {
                change.Confirmed = true;
                Status = MuteStatus.Muted;
            }
            else if (muted == false && (change.Confirmed || now - change.Requested >= 0.5))
            {
                _changes.Remove(target);
                Status = change.Confirmed ? MuteStatus.Overridden : MuteStatus.Unsupported;
                _untouched[target] = Status;
            }
            else
            {
                Status = MuteStatus.Starting;
            }
            return;
        }

        if (_untouched.TryGetValue(target, out var skip))
        {
            Status = skip;
            return;
        }

        if (now < AllowStartSoundUntil)
        {
            Status = MuteStatus.Starting;
            return;
        }

        var currentMuted = output.IsMuted(target);
        if (currentMuted is null)
        {
            Status = MuteStatus.Unsupported;
            return;
        }

        if (currentMuted.Value)
        {
            Status = MuteStatus.AlreadyMuted;
            _untouched[target] = Status;
        }
        else if (output.SetMuted(true, target))
        {
            _changes[target] = new Change { Requested = now };
            Status = MuteStatus.Starting;
        }
        else
        {
            Status = MuteStatus.Unsupported;
            _untouched[target] = Status;
        }
    }

    private void Restore(string device, double now, IMuteOutput output)
    {
        if (!_changes.TryGetValue(device, out var change)) return;
        change.RestoringSince ??= now;

        var muted = output.IsMuted(device);
        if (muted == false)
        {
            _changes.Remove(device);
            return;
        }

        if (muted is null)
        {
            if (now - change.RestoringSince.Value >= 5.0)
            {
                _changes.Remove(device);
                _restoreFailed = true;
            }
            return;
        }

        if (change.RestoreAccepted)
        {
            if (now - change.RestoringSince.Value >= 1.0)
            {
                _changes.Remove(device);
                _restoreFailed = true;
            }
            return;
        }

        if (change.LastRestore is null || now - change.LastRestore.Value >= 0.25)
        {
            change.LastRestore = now;
            if (output.SetMuted(false, device))
            {
                change.RestoreAccepted = true;
                if (output.IsMuted(device) == false)
                {
                    _changes.Remove(device);
                    return;
                }
            }
        }

        if (now - change.RestoringSince.Value >= 5.0)
        {
            _changes.Remove(device);
            _restoreFailed = true;
        }
    }

    public void RestoreAll(double now, IMuteOutput output)
    {
        _started = null;
        _untouched.Clear();
        AllowStartSoundUntil = 0;
        foreach (var device in _changes.Keys.ToList())
            Restore(device, now, output);
        Status = NeedsRestore ? MuteStatus.Restoring : (_restoreFailed ? MuteStatus.Failed : MuteStatus.Off);
    }

    public static string Describe(MuteStatus status) => status switch
    {
        MuteStatus.Off => "已关闭",
        MuteStatus.Unavailable => "未检测到微信输入法音频进程",
        MuteStatus.Idle => "就绪（录音时自动静音）",
        MuteStatus.Starting => "正在静音系统声音…",
        MuteStatus.Muted => "录音中，已静音系统声音",
        MuteStatus.AlreadyMuted => "录音中（系统原本已静音）",
        MuteStatus.Overridden => "录音中（已保留你的手动取消静音）",
        MuteStatus.Unsupported => "当前输出设备不支持静音控制",
        MuteStatus.TimedOut => "单次静音超时，已自动恢复声音",
        MuteStatus.Restoring => "正在恢复系统声音…",
        MuteStatus.Failed => "恢复声音失败，请检查系统音量",
        _ => status.ToString()
    };
}
