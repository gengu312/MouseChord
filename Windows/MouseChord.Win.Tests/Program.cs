using System.IO;
using System.Text;
using MouseChord.Win.Core;

namespace MouseChord.Win.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        Run("Chord parsing and normalization", TestChords);
        Run("WeTypeSharedData protobuf decoding", TestWeTypeSharedData);
        Run("Config validation and persistence", TestConfig);
        Run("VoiceRouter RAlt & MButton click/hold/hands-free", TestVoiceRouterCore);
        Run("VoiceRouter any-key stop, Esc cancel, and UU bridge", TestVoiceRouterHandsFreeAndBridge);
        Run("VoiceRouter stuck-key safety, modes, and ForceReset", TestVoiceRouterSafetyAndModes);
        Run("MuteSession full safety invariants", TestMuteSession);
        Run("Cues WAV synthesis for all 4 styles", TestCues);
        Run("UuBridgePolicy device discovery & delivery selection", TestUuPolicy);

        Console.WriteLine($"\nSummary: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    private static void AssertThrows<TEx>(Action action, string msg) where TEx : Exception
    {
        try { action(); }
        catch (TEx) { return; }
        throw new Exception($"Expected {typeof(TEx).Name}: {msg}");
    }

    private static void TestChords()
    {
        var c1 = new Chord("Ctrl + Win");
        var c2 = new Chord("win+ctrl");
        Assert(c1.Equals(c2), "ctrl+win should normalize identically regardless of order");
        Assert(c1.HasWinKey, "ctrl+win has win key");
        Assert(!c1.HasAltKey, "ctrl+win has no alt key");

        var c3 = new Chord("ctrl+win+shift");
        Assert(c3.Keys.Count == 3, "ctrl+win+shift has 3 keys");
        Assert(!c1.Equals(c3), "different chords must not be equal");

        var f13 = new Chord("f13");
        Assert(f13.Keys.Count == 1 && f13.Keys[0].Vk == 0x7C, "f13 valid standalone");

        AssertThrows<ArgumentException>(() => _ = new Chord(""), "empty rejected");
        AssertThrows<ArgumentException>(() => _ = new Chord("a"), "bare letter rejected");
        AssertThrows<ArgumentException>(() => _ = new Chord("ctrl+ctrl"), "duplicate mod rejected");
        AssertThrows<ArgumentException>(() => _ = new Chord("ctrl+unknownkey"), "unknown key rejected");
    }

    private static void TestWeTypeSharedData()
    {
        // Exact field 8 payload observed in Windows WeType 3.0.3.8 WeTypeSharedData.pb:
        // field 8 (tag 0x42, len 36): 08 01 10 00 1a 0a "Ctrl + Win" 22 12 "Ctrl + Win + Shift"
        byte[] inner = Convert.FromHexString("080110001a0a4374726c202b2057696e22124374726c202b2057696e202b205368696674");
        byte[] full = [0x08, 0x01, 0x42, (byte)inner.Length, .. inner];

        var decoded = WeTypeSharedDataReader.Decode(full);
        Assert(decoded is not null, "should decode valid WeTypeSharedData");
        Assert(decoded!.Hold == "ctrl+win", $"hold mismatch: {decoded.Hold}");
        Assert(decoded.Click == "ctrl+win+shift", $"click mismatch: {decoded.Click}");

        Assert(WeTypeSharedDataReader.Decode([0xFF, 0xFF, 0xFF]) is null, "corrupt data returns null");
    }

    private static void TestConfig()
    {
        var cfg = new Config();
        cfg.Validate();

        var tmp = Path.Combine(Path.GetTempPath(), $"mc-test-{Guid.NewGuid():N}.json");
        try
        {
            cfg.ThresholdMs = 300;
            cfg.SoundStyle = SoundStyle.Chime;
            cfg.CueVolume = 0.65;
            cfg.UuBridgeStyle = BridgeStyle.Hidden;
            cfg.Write(tmp);
            var read = Config.Read(tmp);
            Assert(cfg.Equals(read) && read.UuBridgeStyle == BridgeStyle.Hidden, "round-trip config must match");
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }

        var bad1 = new Config { ClickChord = "ctrl+win", HoldChord = "ctrl+win", Mode = VoiceMode.Both };
        AssertThrows<ArgumentException>(() => bad1.Validate(), "identical click/hold in Both rejected");

        var bad2 = new Config { ThresholdMs = 50 };
        AssertThrows<ArgumentException>(() => bad2.Validate(), "threshold < 100 rejected");

        var bad3 = new Config { CueVolume = 1.5 };
        AssertThrows<ArgumentException>(() => bad3.Validate(), "volume > 1 rejected");
    }

    private static void TestVoiceRouterCore()
    {
        var cfg = new Config { ThresholdMs = 250 };
        var r = new VoiceRouter(cfg);

        // 1. RAlt short click -> HandsFree
        var (sw1, a1) = r.OnTriggerDown(TriggerKind.RightAlt, 1000, false);
        Assert(sw1 && a1.Count == 0 && r.State == RouterState.Pending, "RAlt down enters Pending");

        // Auto-repeat while pending must be swallowed silently
        var (swRep, aRep) = r.OnTriggerDown(TriggerKind.RightAlt, 1100, false);
        Assert(swRep && aRep.Count == 0 && r.State == RouterState.Pending, "auto-repeat ignored");

        var (sw2, a2) = r.OnTriggerUp(TriggerKind.RightAlt, 1120);
        Assert(sw2 && r.State == RouterState.HandsFree, "short release enters HandsFree");
        Assert(a2.Any(x => x.Kind == RouterActionKind.TapClickChord) && a2.Any(x => x.Kind == RouterActionKind.PlayStartCue), "fires start cue and click chord");

        // 2. Second click with MButton stops HandsFree cleanly & drains release
        var (sw3, a3) = r.OnTriggerDown(TriggerKind.MiddleButton, 2000, false);
        Assert(sw3 && r.State == RouterState.DrainingRelease, "2nd trigger stops HandsFree");
        Assert(a3.Any(x => x.Kind == RouterActionKind.TapClickChord) && a3.Any(x => x.Kind == RouterActionKind.PlayEndCue), "stops HandsFree with click chord + end cue");

        var (sw4, a4) = r.OnTriggerUp(TriggerKind.MiddleButton, 2080);
        Assert(sw4 && a4.Count == 0 && r.State == RouterState.Idle, "release drains back to Idle without restarting");

        // 3. MButton long hold (>= 250ms) -> Hold-to-Talk -> release stops
        var (sw5, a5) = r.OnTriggerDown(TriggerKind.MiddleButton, 3000, false);
        Assert(sw5 && a5.Count == 0 && r.State == RouterState.Pending, "MButton down enters Pending");

        var tBefore = r.OnTimerTick(3200);
        Assert(tBefore.Count == 0 && r.State == RouterState.Pending, "before threshold stays Pending");

        var tAt = r.OnTimerTick(3250);
        Assert(r.State == RouterState.Holding && tAt.Any(x => x.Kind == RouterActionKind.BeginHoldChord), "at threshold begins Hold");

        var (sw6, a6) = r.OnTriggerUp(TriggerKind.MiddleButton, 4500);
        Assert(sw6 && r.State == RouterState.Idle && a6.Any(x => x.Kind == RouterActionKind.EndHoldChord) && a6.Any(x => x.Kind == RouterActionKind.PlayEndCue), "release ends Hold");
    }

    private static void TestVoiceRouterHandsFreeAndBridge()
    {
        var cfg = new Config { ThresholdMs = 250, AnyKeyStopsHandsFree = true, EnableUuMacBridge = true };
        var r = new VoiceRouter(cfg);

        // Start HandsFree inside UU Mac window -> opens Bridge
        r.OnTriggerDown(TriggerKind.RightAlt, 100, isUuMacActive: true);
        var (_, startActs) = r.OnTriggerUp(TriggerKind.RightAlt, 180);
        Assert(startActs[0].Kind == RouterActionKind.OpenBridge, "UU Mac opens bridge BEFORE chord");
        Assert(r.State == RouterState.HandsFree && r.BridgeActive, "HandsFree + Bridge active");
        r.OnWeTypeRecordingObserved(true);

        // Pure modifier (LCtrl = 0xA2) must NOT stop HandsFree
        var (swMod, aMod) = r.OnOtherKeyDown(0xA2, isModifier: true, 300);
        Assert(!swMod && aMod.Count == 0 && r.State == RouterState.HandsFree, "modifier alone does not stop HandsFree");

        // Pressing Enter (0x0D) stops HandsFree, consumes Enter down+up, and finalizes Bridge (NEVER leaks Enter!)
        var (swEnt, aEnt) = r.OnOtherKeyDown(0x0D, isModifier: false, 500);
        Assert(swEnt && r.State == RouterState.Idle, "Enter stops HandsFree and is consumed");
        Assert(aEnt.Any(x => x.Kind == RouterActionKind.TapClickChord) && aEnt.Any(x => x.Kind == RouterActionKind.FinalizeBridge), "sends stop chord + FinalizeBridge");
        Assert(r.OnOtherKeyUp(0x0D), "matching Enter keyup is also consumed");
        Assert(!r.OnOtherKeyUp(0x0D), "subsequent Enter keyup passes normally");

        // Start HandsFree in UU Mac window and press Esc -> passes Esc to WeType and cancels Bridge
        r.OnTriggerDown(TriggerKind.RightAlt, 1000, isUuMacActive: true);
        r.OnTriggerUp(TriggerKind.RightAlt, 1080);
        var (swEsc, aEsc) = r.OnOtherKeyDown(0x1B, isModifier: false, 1200);
        Assert(!swEsc && r.State == RouterState.Idle, "Esc passes to WeType and resets state");
        Assert(aEsc.Count == 1 && aEsc[0].Kind == RouterActionKind.CancelBridge, "Esc cancels Bridge without pasting");

        // Long hold in UU Mac window -> OpenBridge at 250ms, FinalizeBridge on release
        r.OnTriggerDown(TriggerKind.MiddleButton, 2000, isUuMacActive: true);
        var holdActs = r.OnTimerTick(2260);
        Assert(holdActs[0].Kind == RouterActionKind.OpenBridge && holdActs.Any(x => x.Kind == RouterActionKind.BeginHoldChord), "hold opens Bridge first");
        var (_, endHoldActs) = r.OnTriggerUp(TriggerKind.MiddleButton, 3100);
        Assert(endHoldActs.Any(x => x.Kind == RouterActionKind.EndHoldChord) && endHoldActs.Any(x => x.Kind == RouterActionKind.FinalizeBridge), "hold release finalizes Bridge");
    }

    private static void TestVoiceRouterSafetyAndModes()
    {
        // Hold-only mode starts immediately at 0ms
        var rHold = new VoiceRouter(new Config { Mode = VoiceMode.Hold });
        var (_, a0) = rHold.OnTriggerDown(TriggerKind.RightAlt, 100, false);
        Assert(rHold.State == RouterState.Holding && a0.Any(x => x.Kind == RouterActionKind.BeginHoldChord), "Hold-only starts immediately");

        // Max-hold 180s safety timeout -> safely releases hold chord
        var maxHoldActs = rHold.OnTimerTick(180_200);
        Assert(rHold.State == RouterState.Idle && maxHoldActs.Any(x => x.Kind == RouterActionKind.EndHoldChord), "max hold timeout releases held chord");

        // Safety ForceReset releases held chord and cancels bridge
        rHold.OnTriggerDown(TriggerKind.RightAlt, 1000, isUuMacActive: true);
        var resetActs = rHold.ForceReset();
        Assert(rHold.State == RouterState.Idle && resetActs.Any(x => x.Kind == RouterActionKind.EndHoldChord) && resetActs.Any(x => x.Kind == RouterActionKind.CancelBridge), "ForceReset cleans up everything");

        // Unconfirmed HandsFree timeout cleans up stuck state
        var rBoth = new VoiceRouter(new Config { ThresholdMs = 250 });
        rBoth.OnTriggerDown(TriggerKind.RightAlt, 100, isUuMacActive: true);
        rBoth.OnTriggerUp(TriggerKind.RightAlt, 150);
        var timeoutActs = rBoth.OnTimerTick(3000);
        Assert(rBoth.State == RouterState.Idle && timeoutActs.Any(x => x.Kind == RouterActionKind.CancelBridge), "unconfirmed HandsFree auto-cancels");
    }

    private sealed class FakeMuteOutput : IMuteOutput
    {
        public string? DefaultOutputId { get; set; } = "spk";
        public Dictionary<string, bool?> MutedMap { get; } = new() { ["spk"] = false, ["hp"] = false };
        public int SetMuteCalls { get; private set; }
        public int UnmuteCalls { get; private set; }

        public bool? IsMuted(string id) => MutedMap.TryGetValue(id, out var v) ? v : null;
        public bool SetMuted(bool muted, string id)
        {
            if (!MutedMap.ContainsKey(id) || MutedMap[id] is null) return false;
            if (muted) SetMuteCalls++; else UnmuteCalls++;
            MutedMap[id] = muted;
            return true;
        }
    }

    private static void TestMuteSession()
    {
        var outDev = new FakeMuteOutput();
        var m = new MuteSession();

        // 1. Respect AllowStartSoundUntil, then mute & confirm & restore
        m.AllowStartSoundUntil = 1.2;
        m.Update(RecordingInputState.Active, true, 1.0, outDev);
        Assert(m.Status == MuteStatus.Starting && outDev.MutedMap["spk"] == false, "waits for start sound");

        m.Update(RecordingInputState.Active, true, 1.25, outDev);
        Assert(outDev.MutedMap["spk"] == true, "mutes after start sound");
        m.Update(RecordingInputState.Active, true, 1.3, outDev);
        Assert(m.Status == MuteStatus.Muted, "confirms muted");

        // 2. Device switch mid-recording (spk -> hp) restores spk and mutes hp
        outDev.DefaultOutputId = "hp";
        m.Update(RecordingInputState.Active, true, 2.0, outDev);
        Assert(outDev.MutedMap["spk"] == false && outDev.MutedMap["hp"] == true, "switches mute cleanly across devices");
        m.Update(RecordingInputState.Active, true, 2.1, outDev);
        Assert(m.Status == MuteStatus.Muted, "confirms hp muted");

        // 3. User manually unmutes hp during recording -> Overridden, does NOT re-mute
        outDev.MutedMap["hp"] = false;
        m.Update(RecordingInputState.Active, true, 2.5, outDev);
        Assert(m.Status == MuteStatus.Overridden && outDev.MutedMap["hp"] == false, "respects manual unmute override");
        m.Update(RecordingInputState.Active, true, 3.0, outDev);
        Assert(outDev.MutedMap["hp"] == false, "stays unmuted after override");

        // 4. End recording
        m.Update(RecordingInputState.Idle, true, 4.0, outDev);
        Assert(m.Status == MuteStatus.Idle && !m.NeedsRestore, "returns idle cleanly");

        // 5. Already muted before recording -> untouched and stays muted after
        outDev.DefaultOutputId = "spk";
        outDev.MutedMap["spk"] = true;
        int prevUnmutes = outDev.UnmuteCalls;
        m.Update(RecordingInputState.Active, true, 10.0, outDev);
        Assert(m.Status == MuteStatus.AlreadyMuted, "recognizes already muted");
        m.Update(RecordingInputState.Idle, true, 12.0, outDev);
        Assert(outDev.MutedMap["spk"] == true && outDev.UnmuteCalls == prevUnmutes, "keeps already-muted device muted");

        // 6. 300s timeout restores muted device
        outDev.MutedMap["spk"] = false;
        m.Update(RecordingInputState.Active, true, 20.0, outDev);
        m.Update(RecordingInputState.Active, true, 20.1, outDev);
        Assert(outDev.MutedMap["spk"] == true, "muted before timeout");
        m.Update(RecordingInputState.Active, true, 321.0, outDev);
        Assert(m.Status == MuteStatus.TimedOut && outDev.MutedMap["spk"] == false, "300s timeout restores speaker");
    }

    private static void TestCues()
    {
        foreach (var style in Enum.GetValues<SoundStyle>())
        {
            foreach (var cue in Enum.GetValues<CueKind>())
            {
                var wav = Cues.SynthesizeWav(style, cue, 0.8);
                Assert(wav.Length > 44, $"{style}/{cue} wav too short");
                Assert(Encoding.ASCII.GetString(wav, 0, 4) == "RIFF", "RIFF header");
                Assert(Encoding.ASCII.GetString(wav, 8, 4) == "WAVE", "WAVE header");
                int sampleRate = BitConverter.ToInt32(wav, 24);
                Assert(sampleRate == 48_000, "48kHz sample rate");
                bool anyNonZero = wav.Skip(44).Any(b => b != 0);
                Assert(anyNonZero, $"{style}/{cue} PCM must contain audio");
            }
        }

        var silent = Cues.SynthesizeWav(SoundStyle.Classic, CueKind.Start, 0.0);
        Assert(silent.Skip(44).All(b => b == 0), "volume 0 produces silence");

        // Verify hardware wake-up lead-in + tail padding math
        var raw = Cues.SynthesizeWav(SoundStyle.Classic, CueKind.Start, 0.8);
        var padded = Cues.SynthesizeWav(SoundStyle.Classic, CueKind.Start, 0.8, leadInMs: 190, tailMs: 45);
        int expectedExtraBytes = (190 + 45) * 48_000 / 1000 * 2;
        Assert(padded.Length == raw.Length + expectedExtraBytes, $"padded length mismatch: {padded.Length} vs {raw.Length + expectedExtraBytes}");
        // Lead-in uses tiny +/-1 LSB wake-up carrier (<= 1 amplitude, completely inaudible)
        short s0 = BitConverter.ToInt16(padded, 44);
        short s1 = BitConverter.ToInt16(padded, 46);
        Assert(s0 == 1 && s1 == -1, $"expected +/-1 wake-up carrier, got {s0},{s1}");
    }

    private static void TestUuPolicy()
    {
        const string sampleJson = """
        {
          "success": true,
          "data": {
            "items": [
              {"deviceId": "1", "deviceName": "DesktopWin", "platform": "Windows"},
              {"deviceId": "2", "deviceName": "MacMini M1", "platform": "macOS"},
              {"deviceId": "3", "deviceName": "MacMini M5Pro", "platform": "macOS"},
              {"deviceId": "4", "deviceName": "DupMac", "platform": "macOS"},
              {"deviceId": "5", "deviceName": "DupMac", "platform": "macOS"}
            ]
          }
        }
        """;

        var titles = UuBridgePolicy.ParseMacDeviceTitles(sampleJson);
        Assert(titles.Count == 2 && titles.Contains("MacMini M1") && titles.Contains("MacMini M5Pro"), "only unique macOS names included");
        Assert(!titles.Contains("DesktopWin") && !titles.Contains("DupMac"), "Windows & duplicate names excluded");

        Assert(UuBridgePolicy.IsMacRemoteWindow("GameViewer", "Qt51519QWindowIcon", "MacMini M5Pro", titles), "matches Mac UU window");
        Assert(!UuBridgePolicy.IsMacRemoteWindow("GameViewer", "Qt51519QWindowIcon", "网易UU远程", titles), "rejects lobby window");
        Assert(!UuBridgePolicy.IsMacRemoteWindow("GameViewer", "Qt51519QWindowIcon", "DesktopWin", titles), "rejects Windows remote");
        Assert(!UuBridgePolicy.IsMacRemoteWindow("notepad", "Notepad", "MacMini M5Pro", titles), "rejects non-GameViewer");

        Assert(UuBridgePolicy.SelectTextForDelivery("你好", "old", true) == "你好", "prefers box text");
        Assert(UuBridgePolicy.SelectTextForDelivery("", "fallback", true) == "fallback", "falls back to WeType clipboard when box empty");
        Assert(UuBridgePolicy.SelectTextForDelivery("", "unrelated", false) is null, "ignores non-WeType clipboard");
    }
}
