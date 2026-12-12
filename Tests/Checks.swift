import AppKit
import AVFoundation

@main
enum Checks {
    static func main() throws {
        try checkWeType()
        try checkCues()
        try checkModes()
        try checkRecordingMute()
        let defaults = Config()
        var idle = Router(defaults)
        for button in 0...5 {
            precondition(!idle.press(button, at: 0, app: "com.apple.Safari").0)
        }
        var config = defaults
        config.middle = true
        config.sides = true
        try config.validate()
        let click = try Chord("fn+space")
        let hold = try Chord("rcmd")
        var router = Router(config)
        for duration in 0...500 {
            precondition(router.press(2, at: 0, app: "").0)
            precondition(router.press(2, at: 100, app: "").1.isEmpty)
            let result = router.lift(2, at: UInt64(duration) * 1_000_000)
            precondition(result.0)
            precondition(result.1 == (duration < 250 ? [.perform(.stroke(click))] : [.start(hold), .release]))
            precondition(!router.lift(2, at: 999_000_000).0)
        }
        _ = router.press(2, at: 1, app: "")
        precondition(router.tick(250_000_000).isEmpty)
        precondition(router.tick(250_000_001) == [.start(hold)])
        precondition(router.tick(900_000_001).isEmpty)
        precondition(router.lift(2, at: 999_000_000).1 == [.release])
        _ = router.press(2, at: 0, app: "")
        precondition(router.cancel().isEmpty && router.tick(500_000_000).isEmpty)
        _ = router.press(2, at: 0, app: "")
        _ = router.tick(500_000_000)
        precondition(router.cancel() == [.release])
        precondition(router.cancel().isEmpty)
        var watch = ButtonWatch()
        precondition(!watch.expired(2, down: false, now: 0))
        precondition(!watch.expired(2, down: true, now: 49_000_000))
        precondition(!watch.expired(2, down: false, now: 50_000_000))
        precondition(watch.expired(2, down: false, now: 100_000_000))
        watch.clear(2)
        precondition(!watch.expired(2, down: true, now: 0))
        precondition(watch.expired(2, down: true, now: 300_000_000_000))

        for button in 3...4 {
            let next = button == 4
            for app in ["com.apple.Safari", "org.mozilla.firefox", "com.binarynights.ForkLift3",
                        "com.operasoftware.Opera"] {
                precondition(router.press(button, at: 0, app: app).1 == [.perform(.swipe(next))])
                precondition(router.lift(button, at: 1).0)
            }
            for app in ["com.microsoft.edgemac", "com.google.android.studio", "notion.id",
                        "com.tinyspeck.slackmacgap", "md.obsidian"] {
                let chord = try Chord(app == "md.obsidian" ? (next ? "cmd+option+right" : "cmd+option+left")
                                      : (next ? "cmd+]" : "cmd+["))
                precondition(router.press(button, at: 0, app: app).1 == [.perform(.stroke(chord))])
                precondition(router.lift(button, at: 1).0)
            }
            var custom = config
            custom.global.mode = .swipe
            var overrides = Router(custom)
            for app in ["com.netease.uuremote", "com.youqu.todesk.mac", "com.carriez.rustdesk",
                        "com.microsoft.rdc.macos"] {
                precondition(!overrides.press(button, at: 0, app: app).0)
            }
            precondition(!router.press(button, at: 0, app: "unknown").0)
        }

        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: url) }
        try config.write(url)
        let decoded = try Config.read(url)
        precondition(decoded == config)
        var invalid = config
        invalid.rules.append(config.rules[0])
        precondition((try? invalid.write(url)) == nil)
        invalid = config
        invalid.threshold = -1
        precondition((try? invalid.validate()) == nil)
        invalid = config
        invalid.click = "rcmd"
        precondition((try? invalid.validate()) == nil)
        for text in ["", "f", "cmd++v", "return", "cmd+enter", "cmd+cmd", "a"] {
            precondition((try? Chord(text)) == nil)
        }

        var events: [CGEvent] = []
        var locations: [CGEventTapLocation] = []
        let emitter = Emitter { event, location in
            events.append(event)
            locations.append(location)
        }
        _ = router.press(2, at: 0, app: "")
        emitter.run(router.lift(2, at: 100_000_000).1, button: 2)
        _ = router.press(2, at: 0, app: "")
        emitter.run(router.tick(300_000_000), button: 2)
        precondition(events.map { $0.type } == [.flagsChanged, .keyDown, .keyUp, .flagsChanged, .flagsChanged])
        precondition(events[1].flags.contains(.maskSecondaryFn))
        precondition(events[4].flags.contains(.maskCommand))
        precondition(events[4].flags.rawValue & 0x10 != 0)
        emitter.run(router.cancel(), button: 2)
        emitter.release()
        precondition(locations == Array(repeating: .cghidEventTap, count: 6))
        precondition(events.map { $0.getIntegerValueField(.keyboardEventKeycode) } == [63,49,49,63,54,54])
        precondition(events.last?.flags == [])
        events.removeAll()
        locations.removeAll()
        emitter.run([.perform(.swipe(false)), .perform(.swipe(true))], button: 3)
        precondition(locations == Array(repeating: .cgSessionEventTap, count: 4))
        precondition(events.map { $0.getIntegerValueField(CGEventField(rawValue: 132)!) } == [1,4,1,4])
        precondition(events.map { $0.getIntegerValueField(CGEventField(rawValue: 115)!) } == [4,0,8,0])
        emitter.run([.perform(.stroke(try Chord("cmd+[")))], button: 3)
        precondition(locations == Array(repeating: .cgSessionEventTap, count: 8))
        print("Passed timing, cancellation, routing, configuration, events, cues and recording mute checks")
    }

    static func checkModes() throws {
        let legacy = try JSONEncoder().encode(Config())
        let fields = try JSONSerialization.jsonObject(with: legacy) as! [String: Any]
        for name in ["voiceMode", "hideMenuBar", "soundStyle", "startSound", "endSound", "cueVolume"] {
            precondition(fields[name] == nil)
        }
        var config = try JSONDecoder().decode(Config.self, from: legacy)
        precondition(config.mode == .both && !config.menuHidden && config.hidden)
        precondition(config.style == .classic && config.playStart && config.playEnd)
        config.menuHidden = true
        config.style = .chime
        config.playStart = false
        config.middle = true
        config.mode = .toggle
        config.hold = ""
        try config.validate()
        let restored = try JSONDecoder().decode(Config.self, from: JSONEncoder().encode(config))
        precondition(restored == config && restored.menuHidden && restored.style == .chime)
        precondition(!Cue.start.enabled(in: restored) && Cue.end.enabled(in: restored))
        var toggle = Router(restored)
        let click = try Chord(config.click)
        precondition(toggle.press(2, at: 0, app: "").1.isEmpty)
        precondition(toggle.tick(5_000_000_000).isEmpty)
        precondition(toggle.lift(2, at: 5_000_000_001).1 == [.perform(.stroke(click))])
        precondition(toggle.cancel().isEmpty)
        config.mode = .both
        precondition((try? config.validate()) == nil)
        config.mode = .hold
        config.click = ""
        config.hold = "rcmd"
        try config.validate()
        let chord = try Chord(config.hold)
        var hold = Router(config)
        precondition(hold.press(2, at: 0, app: "").1 == [.start(chord)])
        precondition(hold.press(2, at: 1, app: "").1.isEmpty)
        precondition(hold.tick(900_000_000).isEmpty)
        precondition(hold.lift(2, at: 900_000_001).1 == [.release])
        precondition(hold.press(2, at: 910_000_000, app: "").1 == [.start(chord)])
        precondition(hold.cancel() == [.release])
        precondition(hold.lift(2, at: 910_000_001).1.isEmpty)
        config.playEnd = false
        config.playStart = true
        precondition(Cue.start.enabled(in: config) && !Cue.end.enabled(in: config))
        config.soundLevel = 0
        precondition(!Cue.start.enabled(in: config))
    }

    static func checkCues() throws {
        var sounds = Set<Data>()
        for style in SoundStyle.allCases {
            for cue in Cue.allCases {
                let data = cue.wave(style: style)
                precondition(sounds.insert(data).inserted)
                let audio = try AVAudioPlayer(data: data)
                precondition((0.09...0.35).contains(audio.duration))
                precondition(abs(audio.duration - cue.duration(style: style)) < 0.0001)
                let samples = data.dropFirst(44).withUnsafeBytes { Array($0.bindMemory(to: Int16.self)) }
                precondition(samples.first == 0 && samples.last == 0)
                let peak = samples.map { abs(Int($0)) }.max()!
                precondition((5000..<32767).contains(peak))
            }
        }
        for cue in Cue.allCases {
            let audio = try AVAudioPlayer(data: cue.wave())
            precondition(audio.numberOfChannels == 1 && audio.format.sampleRate == 48_000)
            precondition(abs(audio.duration - (cue == .start ? 0.18 : 0.12)) < 0.0001)
        }
        var config = Config()
        config.middle = true
        precondition(config.soundLevel == 0.8)
        var state = CueState()
        var router = Router(config)
        let click = Router.Output.perform(.stroke(try Chord(config.click)))
        precondition(state.next(click, now: 1, keyAge: 10) == .start)
        precondition(state.next(click, now: 3, keyAge: 1.99) == .end)
        precondition(state.next(click, now: 5, keyAge: 2) == .start)
        precondition(state.next(click, now: 7, keyAge: 1) == .start)
        _ = router.press(2, at: 0, app: "")
        precondition(router.tick(249_000_000).isEmpty)
        let start = router.tick(250_000_000)
        precondition(start.map { state.next($0, now: 8, keyAge: 2) } == [.start])
        precondition(router.tick(500_000_000).isEmpty)
        let end = router.lift(2, at: 600_000_000).1
        precondition(end.map { state.next($0, now: 9, keyAge: 3) } == [.end])
        config.soundLevel = 0
        let saved = try JSONEncoder().encode(config)
        let restored = try JSONDecoder().decode(Config.self, from: saved)
        precondition(restored.soundLevel == 0)
        config.soundLevel = 1.1
        precondition((try? config.validate()) == nil)
    }

    static func checkWeType() throws {
        var body = Data([255, 255, 255, 7])
        func append(_ key: String, _ value: [UInt8]) {
            body.append(UInt8(key.utf8.count))
            body.append(contentsOf: key.utf8)
            body.append(UInt8(value.count))
            body.append(contentsOf: value)
        }
        func file() -> Data {
            let size = UInt32(body.count).littleEndian
            return withUnsafeBytes(of: size) { Data($0) } + body
        }
        append("voiceToggleShortcut_keyCodes", [7] + Array("[63,49]".utf8))
        append("voiceToggleShortcut_tapCount", [1])
        append("voicePTTShortcut_keyCodes", [4] + Array("[63]".utf8))
        append("voicePTTShortcut_tapCount", [1])
        append("voicePTTShortcut_keyCodes", [4] + Array("[54]".utf8))
        for key in ["voiceToggleHotKey", "voicePTTHotKey", "voiceRecorderShortcut_enabled"] {
            append(key, [1])
        }
        let valid = file()
        let found = try WeTypeShortcuts.decode(valid + Data([128, 0]))
        precondition(found.click == "fn+space" && found.hold == "rcmd" && found.enabled)
        for length in 0..<valid.count {
            precondition((try? WeTypeShortcuts.decode(valid.prefix(length))) == nil)
        }
        append("voicePTTShortcut_keyCodes", [12] + Array("[59,58,56,9]".utf8))
        let combo = try WeTypeShortcuts.decode(file())
        precondition(combo.hold == "ctrl+option+shift+v")
        append("voicePTTShortcut_tapCount", [2])
        precondition((try? WeTypeShortcuts.decode(file())) == nil)
        append("voicePTTShortcut_tapCount", [1])
        append("voicePTTShortcut_keyCodes", [])
        precondition((try? WeTypeShortcuts.decode(file())) == nil)
    }
}
