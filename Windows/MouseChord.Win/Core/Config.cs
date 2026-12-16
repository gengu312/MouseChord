using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MouseChord.Win.Core;

public enum VoiceMode
{
    Both,
    Toggle,
    Hold
}

public enum SoundStyle
{
    Classic,
    Wood,
    Chime,
    Drop
}

public enum BridgeStyle
{
    LightGlass,
    Hidden,
    DarkGlass
}

public readonly record struct KeySpec(ushort Vk, bool Extended, bool IsModifier);

public sealed class Chord : IEquatable<Chord>
{
    private static readonly Dictionary<string, KeySpec> ModifierMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = new(0xA2, false, true),
        ["lctrl"] = new(0xA2, false, true),
        ["rctrl"] = new(0xA3, true, true),
        ["win"] = new(0x5B, true, true),
        ["lwin"] = new(0x5B, true, true),
        ["rwin"] = new(0x5C, true, true),
        ["shift"] = new(0xA0, false, true),
        ["lshift"] = new(0xA0, false, true),
        ["rshift"] = new(0xA1, true, true),
        ["alt"] = new(0xA4, false, true),
        ["lalt"] = new(0xA4, false, true),
        ["ralt"] = new(0xA5, true, true),
    };

    private static readonly Dictionary<string, KeySpec> KeyMap = BuildKeyMap();

    private static Dictionary<string, KeySpec> BuildKeyMap()
    {
        var map = new Dictionary<string, KeySpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["space"] = new(0x20, false, false),
            ["enter"] = new(0x0D, false, false),
            ["esc"] = new(0x1B, false, false),
            ["tab"] = new(0x09, false, false),
            ["left"] = new(0x25, true, false),
            ["up"] = new(0x26, true, false),
            ["right"] = new(0x27, true, false),
            ["down"] = new(0x28, true, false),
            ["["] = new(0xDB, false, false),
            ["]"] = new(0xDD, false, false),
        };
        for (char c = 'a'; c <= 'z'; c++)
            map[c.ToString()] = new((ushort)char.ToUpperInvariant(c), false, false);
        for (char c = '0'; c <= '9'; c++)
            map[c.ToString()] = new((ushort)c, false, false);
        for (int i = 1; i <= 24; i++)
            map[$"f{i}"] = new((ushort)(0x6F + i), false, false);
        return map;
    }

    public IReadOnlyList<KeySpec> Keys { get; }
    public string Normalized { get; }

    public Chord(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("快捷键不能为空。");

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(p => p.ToLowerInvariant())
                        .ToList();
        if (parts.Count == 0 || parts.Count > 4)
            throw new ArgumentException("快捷键格式有误，请使用如 ctrl+win 或 ctrl+win+shift。");

        KeySpec? nonMod = null;
        string? nonModName = null;
        if (KeyMap.TryGetValue(parts[^1], out var k))
        {
            nonMod = k;
            nonModName = parts[^1];
            parts.RemoveAt(parts.Count - 1);
        }

        var mods = new List<(string Name, KeySpec Spec)>();
        var seenVks = new HashSet<ushort>();
        foreach (var p in parts)
        {
            if (!ModifierMap.TryGetValue(p, out var m))
                throw new ArgumentException($"无法识别快捷键成分：{p}");
            if (!seenVks.Add(m.Vk))
                throw new ArgumentException("快捷键包含重复修饰键。");
            mods.Add((CanonicalModifierName(m.Vk), m));
        }

        if (mods.Count == 0 && (nonMod is null || nonMod.Value.Vk < 0x7C || nonMod.Value.Vk > 0x87))
            throw new ArgumentException("快捷键需包含修饰键（Ctrl/Win/Shift/Alt）或使用 F13–F24。");

        mods.Sort((a, b) => a.Spec.Vk.CompareTo(b.Spec.Vk));
        var list = mods.Select(m => m.Spec).ToList();
        var names = mods.Select(m => m.Name).ToList();
        if (nonMod is not null)
        {
            list.Add(nonMod.Value);
            names.Add(nonModName!);
        }

        Keys = list;
        Normalized = string.Join("+", names);
    }

    private static string CanonicalModifierName(ushort vk) => vk switch
    {
        0xA2 => "ctrl",
        0xA3 => "rctrl",
        0x5B => "win",
        0x5C => "rwin",
        0xA0 => "shift",
        0xA1 => "rshift",
        0xA4 => "alt",
        0xA5 => "ralt",
        _ => $"0x{vk:X2}"
    };

    public bool HasWinKey => Keys.Any(k => k.Vk is 0x5B or 0x5C);
    public bool HasAltKey => Keys.Any(k => k.Vk is 0xA4 or 0xA5);

    public bool Equals(Chord? other) => other is not null && Normalized == other.Normalized;
    public override bool Equals(object? obj) => obj is Chord c && Equals(c);
    public override int GetHashCode() => Normalized.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => Normalized;

    public static string NormalizeWeTypeDisplay(string raw)
    {
        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                       .Select(p => p.ToLowerInvariant() switch
                       {
                           "control" => "ctrl",
                           "windows" => "win",
                           "command" => "win",
                           var s => s
                       });
        return string.Join("+", parts);
    }
}

public sealed record WeTypeShortcuts(string Hold, string Click);

public static class WeTypeSharedDataReader
{
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", "Tencent", "WeType", "WeTypeSharedData.pb");

    public static WeTypeShortcuts? TryReadLocal(string? path = null)
    {
        try
        {
            var file = path ?? DefaultPath;
            if (!File.Exists(file)) return null;
            var data = File.ReadAllBytes(file);
            return Decode(data);
        }
        catch
        {
            return null;
        }
    }

    public static WeTypeShortcuts? Decode(ReadOnlySpan<byte> data)
    {
        int i = 0;
        while (i < data.Length)
        {
            if (!TryReadVarint(data, ref i, out ulong tag)) return null;
            int field = (int)(tag >> 3);
            int wire = (int)(tag & 7);
            if (wire == 0)
            {
                if (!TryReadVarint(data, ref i, out _)) return null;
            }
            else if (wire == 2)
            {
                if (!TryReadVarint(data, ref i, out ulong len) || (ulong)(data.Length - i) < len) return null;
                var slice = data.Slice(i, (int)len);
                i += (int)len;
                if (field == 8)
                    return DecodeVoiceSnapshot(slice);
            }
            else if (wire == 1)
            {
                if (data.Length - i < 8) return null;
                i += 8;
            }
            else if (wire == 5)
            {
                if (data.Length - i < 4) return null;
                i += 4;
            }
            else
            {
                return null;
            }
        }
        return null;
    }

    private static WeTypeShortcuts? DecodeVoiceSnapshot(ReadOnlySpan<byte> data)
    {
        string? hold = null;
        string? click = null;
        int i = 0;
        while (i < data.Length)
        {
            if (!TryReadVarint(data, ref i, out ulong tag)) return null;
            int field = (int)(tag >> 3);
            int wire = (int)(tag & 7);
            if (wire == 0)
            {
                if (!TryReadVarint(data, ref i, out _)) return null;
            }
            else if (wire == 2)
            {
                if (!TryReadVarint(data, ref i, out ulong len) || (ulong)(data.Length - i) < len) return null;
                var slice = data.Slice(i, (int)len);
                i += (int)len;
                var str = Encoding.UTF8.GetString(slice);
                if (field == 3) hold = Chord.NormalizeWeTypeDisplay(str);
                else if (field == 4) click = Chord.NormalizeWeTypeDisplay(str);
            }
            else if (wire == 1) { i += 8; }
            else if (wire == 5) { i += 4; }
            else return null;
        }
        if (string.IsNullOrWhiteSpace(hold) && string.IsNullOrWhiteSpace(click)) return null;
        return new WeTypeShortcuts(hold ?? "ctrl+win", click ?? "ctrl+win+shift");
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int offset, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (offset < data.Length && shift <= 63)
        {
            byte b = data[offset++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }
}

public sealed class Config : IEquatable<Config>
{
    public int Version { get; set; } = 1;
    public bool EnableRightAlt { get; set; } = true;
    public bool EnableMiddleButton { get; set; } = true;
    public VoiceMode Mode { get; set; } = VoiceMode.Both;
    public int ThresholdMs { get; set; } = 250;
    public string ClickChord { get; set; } = "ctrl+win+shift";
    public string HoldChord { get; set; } = "ctrl+win";
    public bool AnyKeyStopsHandsFree { get; set; } = true;

    public SoundStyle SoundStyle { get; set; } = SoundStyle.Classic;
    public bool PlayStartSound { get; set; } = true;
    public bool PlayEndSound { get; set; } = true;
    public double CueVolume { get; set; } = 0.8;
    public bool MuteWhileRecording { get; set; } = true;

    public bool EnableUuMacBridge { get; set; } = true;
    public BridgeStyle UuBridgeStyle { get; set; } = BridgeStyle.LightGlass;
    public bool EnableUuCtrlVToCmdV { get; set; } = true;
    public int UuPasteDelayMs { get; set; } = 140;
    public int UuSettleDelayMs { get; set; } = 140;

    public bool HideTrayIcon { get; set; } = false;

    public static string DefaultConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MouseChord", "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public void Validate()
    {
        if (Version != 1)
            throw new ArgumentException("不支持的配置版本。");
        if (ThresholdMs is < 100 or > 1500)
            throw new ArgumentException("长按阈值需在 100–1500 毫秒之间。");
        if (CueVolume is < 0 or > 1)
            throw new ArgumentException("提示音音量需在 0–100% 之间。");
        if (UuPasteDelayMs is < 40 or > 1500)
            throw new ArgumentException("UU 远程粘贴等待需在 40–1500 毫秒之间。");
        if (UuSettleDelayMs is < 40 or > 1500)
            throw new ArgumentException("语音上屏稳定等待需在 40–1500 毫秒之间。");

        var click = new Chord(ClickChord);
        var hold = new Chord(HoldChord);
        if (Mode == VoiceMode.Both && click.Equals(hold))
            throw new ArgumentException("单击语音和按住说话的微信输入法快捷键不能相同。");
    }

    public Config Clone() => JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;

    public static Config Read(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        var cfg = JsonSerializer.Deserialize<Config>(json, JsonOptions)
                  ?? throw new InvalidDataException("配置文件为空。");
        cfg.Validate();
        return cfg;
    }

    public void Write(string path)
    {
        Validate();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    public bool Equals(Config? other)
    {
        if (other is null) return false;
        return Version == other.Version
            && EnableRightAlt == other.EnableRightAlt
            && EnableMiddleButton == other.EnableMiddleButton
            && Mode == other.Mode
            && ThresholdMs == other.ThresholdMs
            && string.Equals(ClickChord, other.ClickChord, StringComparison.OrdinalIgnoreCase)
            && string.Equals(HoldChord, other.HoldChord, StringComparison.OrdinalIgnoreCase)
            && AnyKeyStopsHandsFree == other.AnyKeyStopsHandsFree
            && SoundStyle == other.SoundStyle
            && PlayStartSound == other.PlayStartSound
            && PlayEndSound == other.PlayEndSound
            && Math.Abs(CueVolume - other.CueVolume) < 0.001
            && MuteWhileRecording == other.MuteWhileRecording
            && EnableUuMacBridge == other.EnableUuMacBridge
            && UuBridgeStyle == other.UuBridgeStyle
            && EnableUuCtrlVToCmdV == other.EnableUuCtrlVToCmdV
            && UuPasteDelayMs == other.UuPasteDelayMs
            && UuSettleDelayMs == other.UuSettleDelayMs
            && HideTrayIcon == other.HideTrayIcon;
    }

    public override bool Equals(object? obj) => obj is Config c && Equals(c);
    public override int GetHashCode() => HashCode.Combine(EnableRightAlt, EnableMiddleButton, Mode, ThresholdMs, ClickChord, HoldChord, MuteWhileRecording, EnableUuMacBridge);
}
