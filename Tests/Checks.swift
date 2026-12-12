import AppKit

@main
enum Checks {
    static func main() throws {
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
        let emitter = Emitter { events.append($0) }
        emitter.run([.perform(.stroke(click)), .start(hold)])
        precondition(events.map { $0.type } == [.flagsChanged, .keyDown, .keyUp, .flagsChanged, .flagsChanged])
        precondition(events[1].flags.contains(.maskSecondaryFn))
        precondition(events[4].flags.contains(.maskCommand))
        precondition(events[4].flags.rawValue & 0x10 != 0)
        emitter.release()
        emitter.release()
        precondition(events.map { $0.getIntegerValueField(.keyboardEventKeycode) } == [63,49,49,63,54,54])
        precondition(events.last?.flags == [])
        events.removeAll()
        emitter.run([.perform(.swipe(false)), .perform(.swipe(true))])
        precondition(events.map { $0.getIntegerValueField(CGEventField(rawValue: 132)!) } == [1,4,1,4])
        precondition(events.map { $0.getIntegerValueField(CGEventField(rawValue: 115)!) } == [4,0,8,0])
        print("Passed timing, cancellation, app routing, configuration and event checks")
    }
}
