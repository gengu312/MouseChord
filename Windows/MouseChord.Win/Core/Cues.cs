using System.IO;
using System.Media;
using System.Text;

namespace MouseChord.Win.Core;

public enum CueKind
{
    Start,
    End
}

/// <summary>
/// Synthesizes the exact 48 kHz 16-bit PCM WAV cues from MouseChord macOS (Cues.swift)
/// with adjustable volume and zero external audio asset dependencies.
/// </summary>
public static class Cues
{
    private readonly record struct Note(double Frequency, int DelayMs, int LengthMs, double Level);

    private static Note[] NotesFor(SoundStyle style, CueKind cue) => (style, cue) switch
    {
        (SoundStyle.Classic, CueKind.Start) => [new(740, 0, 105, 0.448), new(988, 55, 125, 0.56)],
        (SoundStyle.Classic, CueKind.End)   => [new(740, 0, 70, 0.364), new(587, 38, 82, 0.308)],
        (SoundStyle.Wood, CueKind.Start)    => [new(554, 0, 115, 0.55), new(1420, 0, 45, 0.21), new(2350, 0, 19, 0.09)],
        (SoundStyle.Wood, CueKind.End)      => [new(370, 0, 125, 0.54), new(950, 0, 49, 0.20), new(1570, 0, 21, 0.09)],
        (SoundStyle.Chime, CueKind.Start)   => [new(880, 0, 285, 0.30), new(1764, 0, 125, 0.07), new(1319, 70, 255, 0.26)],
        (SoundStyle.Chime, CueKind.End)     => [new(784, 0, 220, 0.27), new(1572, 0, 95, 0.06), new(523, 60, 235, 0.32)],
        (SoundStyle.Drop, CueKind.Start)    => [new(470, 0, 150, 0.53)],
        (SoundStyle.Drop, CueKind.End)      => [new(760, 0, 145, 0.43)],
        _ => []
    };

    public static bool IsEnabled(CueKind cue, Config config) =>
        config.CueVolume > 0 && (cue == CueKind.Start ? config.PlayStartSound : config.PlayEndSound);

    public static double DurationSeconds(SoundStyle style, CueKind cue) =>
        NotesFor(style, cue).Max(n => n.DelayMs + n.LengthMs) / 1000.0;

    public static byte[] SynthesizeWav(SoundStyle style, CueKind cue, double volume = 1.0, int leadInMs = 0, int tailMs = 0)
    {
        const int rate = 48_000;
        double vol = Math.Clamp(volume, 0.0, 1.0);
        var notes = NotesFor(style, cue);
        int leadFrames = Math.Max(0, leadInMs) * rate / 1000;
        int tailFrames = Math.Max(0, tailMs) * rate / 1000;
        int toneFrames = (int)Math.Round(DurationSeconds(style, cue) * rate);
        int frames = leadFrames + toneFrames + tailFrames;
        var samples = new double[frames];

        foreach (var note in notes)
        {
            int count = note.LengthMs * rate / 1000;
            int offset = leadFrames + note.DelayMs * rate / 1000;
            double attackSec = style == SoundStyle.Wood ? 0.001 : 0.005;
            double sweep = style == SoundStyle.Drop ? (cue == CueKind.Start ? 1850.0 : -1450.0) : 0.0;

            for (int f = 0; f < count && offset + f < frames; f++)
            {
                double t = (double)f / rate;
                double progress = count > 1 ? (double)f / (count - 1) : 1.0;
                double attack = 0.5 - 0.5 * Math.Cos(Math.PI * Math.Min(t / attackSec, 1.0));
                double fade = 0.5 + 0.5 * Math.Cos(Math.PI * progress);
                double phase = 2.0 * Math.PI * (note.Frequency + sweep * t) * t;
                samples[offset + f] += note.Level * vol * attack * fade * Math.Sin(phase);
            }
        }

        int dataBytes = frames * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVEfmt "u8);
        bw.Write(16);          // PCM chunk size
        bw.Write((short)1);    // PCM format
        bw.Write((short)1);    // Mono
        bw.Write(rate);        // Sample rate
        bw.Write(rate * 2);    // Byte rate
        bw.Write((short)2);    // Block align
        bw.Write((short)16);   // Bits per sample
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int f = 0; f < frames; f++)
        {
            short pcm;
            if (f < leadFrames && vol > 0.001)
            {
                // Inaudible -90 dBFS 1-LSB wake-up carrier so Realtek/Intel SST audio amps exit D3 sleep
                // cleanly before the actual cue note starts.
                pcm = (short)((f & 1) == 0 ? 1 : -1);
            }
            else
            {
                double clamped = Math.Clamp(samples[f], -1.0, 1.0);
                pcm = (short)Math.Round(clamped * short.MaxValue);
            }
            bw.Write(pcm);
        }
        bw.Flush();
        return ms.ToArray();
    }
}

public sealed class CuePlayer
{
    private const long EndpointIdleWakeupThresholdMs = 3500;
    private const int ColdWakeupLeadInMs = 190;
    private const int WarmLeadInMs = 15;
    private const int TailPadMs = 45;

    private readonly object _lock = new();
    private readonly Dictionary<(SoundStyle, CueKind, int, int, int), byte[]> _cache = [];
    private long _lastPlaybackFinishedTick;

    /// <summary>
    /// Plays a cue asynchronously with automatic hardware-sleep wake-up lead-in (for Realtek SST /
    /// Bluetooth endpoints that enter D3 idle after a few seconds of silence).
    /// Returns the total WAV duration in milliseconds (lead-in + tone + tail).
    /// </summary>
    public int Play(CueKind cue, SoundStyle style, double volume, bool forceWakeup = false, Action? onCompleted = null)
    {
        if (volume <= 0.001)
        {
            onCompleted?.Invoke();
            return 0;
        }

        long now = Environment.TickCount64;
        long lastFinished = Interlocked.Read(ref _lastPlaybackFinishedTick);
        bool needWakeup = forceWakeup || lastFinished == 0 || (now - lastFinished >= EndpointIdleWakeupThresholdMs);
        int leadInMs = needWakeup ? ColdWakeupLeadInMs : WarmLeadInMs;
        int toneMs = (int)Math.Round(Cues.DurationSeconds(style, cue) * 1000.0);
        int totalMs = leadInMs + toneMs + TailPadMs;

        int volKey = (int)Math.Round(Math.Clamp(volume, 0.0, 1.0) * 100);
        byte[] wav;
        lock (_lock)
        {
            var key = (style, cue, volKey, leadInMs, TailPadMs);
            if (!_cache.TryGetValue(key, out wav!))
            {
                wav = Cues.SynthesizeWav(style, cue, volKey / 100.0, leadInMs, TailPadMs);
                _cache[key] = wav;
            }
        }

        _ = Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(wav, writable: false);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
                Interlocked.Exchange(ref _lastPlaybackFinishedTick, Environment.TickCount64);
            }
            catch
            {
                // Ignore transient audio device errors
            }
            finally
            {
                onCompleted?.Invoke();
            }
        });

        return totalMs;
    }
}
