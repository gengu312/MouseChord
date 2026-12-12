import Foundation

struct Problem: LocalizedError {
    let errorDescription: String?
    init(_ text: String) { errorDescription = text }
}

struct Chord: Equatable {
    static let modifiers: [String: UInt16] = [
        "cmd": 55, "rcmd": 54, "shift": 56, "rshift": 60,
        "option": 58, "roption": 61, "ctrl": 59, "rctrl": 62, "fn": 63
    ]
    static let keys: [String: UInt16] = [
        "a":0,"s":1,"d":2,"f":3,"h":4,"g":5,"z":6,"x":7,"c":8,"v":9,
        "b":11,"q":12,"w":13,"e":14,"r":15,"y":16,"t":17,"1":18,"2":19,
        "3":20,"4":21,"6":22,"5":23,"9":25,"7":26,"8":28,"0":29,"]":30,
        "o":31,"u":32,"[":33,"i":34,"p":35,"l":37,"j":38,"k":40,"n":45,
        "m":46,"space":49,"left":123,"right":124,"up":126,"down":125,
        "f13":105,"f14":107,"f15":113,"f16":106,"f17":64,"f18":79,"f19":80
    ]
    let codes: [UInt16]

    init(_ text: String) throws {
        var parts = text.lowercased().components(separatedBy: "+").map {
            $0.trimmingCharacters(in: .whitespaces)
        }
        let key = parts.last.flatMap { Self.keys[$0] }
        if key != nil { parts.removeLast() }
        let mods = parts.compactMap { Self.modifiers[$0] }
        guard mods.count == parts.count, Set(mods).count == mods.count,
              !mods.isEmpty || [105,107,113,106,64,79,80].contains(key ?? 0) else {
            throw Problem("快捷键格式有误，请用修饰键、组合键或 F13–F19。")
        }
        codes = mods.sorted() + (key.map { [$0] } ?? [])
    }
}

enum Mode: String, Codable, CaseIterable {
    case automatic, pass, swipe, custom
    var title: String {
        switch self {
        case .automatic: return "通用导航"
        case .pass: return "原样放行"
        case .swipe: return "滑动手势"
        case .custom: return "快捷键"
        }
    }
}

enum Action: Equatable {
    case swipe(Bool)
    case stroke(Chord)
}

struct Rule: Codable, Equatable, Identifiable {
    var id = UUID()
    enum CodingKeys: String, CodingKey { case app, mode, back, forward }
    static func == (lhs: Rule, rhs: Rule) -> Bool {
        lhs.app == rhs.app && lhs.mode == rhs.mode && lhs.back == rhs.back && lhs.forward == rhs.forward
    }
    var app = ""
    var mode = Mode.custom
    var back = "cmd+["
    var forward = "cmd+]"

    func action(_ id: String, forward next: Bool) -> Action? {
        switch mode {
        case .automatic:
            guard id.hasPrefix("com.apple.") || id.hasPrefix("com.binarynights.ForkLift")
                    || ["org.mozilla.firefox", "com.operasoftware.Opera"].contains(id)
            else { return nil }
            return .swipe(next)
        case .pass: return nil
        case .swipe: return .swipe(next)
        case .custom: return (try? Chord(next ? forward : back)).map(Action.stroke)
        }
    }
}

enum VoiceMode: String, Codable, CaseIterable {
    case both, toggle, hold
}

struct Config: Codable, Equatable {
    var version = 1
    var middle = false
    var sides = false
    var hidden = true
    private var hideMenuBar: Bool?
    private var voiceMode: VoiceMode?
    private var soundStyle: SoundStyle?
    private var startSound: Bool?
    private var endSound: Bool?
    private var muteWhileRecording: Bool?
    var threshold = 250
    var click = "fn+space"
    var hold = "rcmd"
    var cueVolume: Double?
    var autoMute: Bool {
        get { muteWhileRecording ?? false }
        set { muteWhileRecording = newValue ? true : nil }
    }
    var menuHidden: Bool {
        get { hideMenuBar ?? false }
        set { hideMenuBar = newValue ? true : nil }
    }
    var mode: VoiceMode {
        get { voiceMode ?? .both }
        set { voiceMode = newValue == .both ? nil : newValue }
    }
    var style: SoundStyle {
        get { soundStyle ?? .classic }
        set { soundStyle = newValue == .classic ? nil : newValue }
    }
    var playStart: Bool {
        get { startSound ?? true }
        set { startSound = newValue ? nil : false }
    }
    var playEnd: Bool {
        get { endSound ?? true }
        set { endSound = newValue ? nil : false }
    }
    var soundLevel: Double {
        get { cueVolume ?? 0.8 }
        set { cueVolume = newValue == 0.8 ? nil : newValue }
    }
    var global = Rule(mode: .automatic)
    var rules = ["com.microsoft.edgemac", "com.google.android.studio", "notion.id",
                 "com.tinyspeck.slackmacgap"].map { Rule(app: $0) }
        + [Rule(app: "md.obsidian", back: "cmd+option+left", forward: "cmd+option+right")]
        + ["com.netease.uuremote", "com.youqu.todesk.mac", "com.carriez.rustdesk",
           "com.microsoft.rdc.macos"].map { Rule(app: $0, mode: .pass) }

    func validate() throws {
        guard (0...1).contains(soundLevel) else { throw Problem("提示音音量超出范围。") }
        guard version == 1, (100...1500).contains(threshold), rules.count <= 500 else {
            throw Problem("请检查配置版本、长按时间（100–1500 毫秒）和规则数量。")
        }
        if mode == .both {
            guard try Chord(click) != Chord(hold) else { throw Problem("请分别设置两个不同的快捷键。") }
        } else {
            _ = try Chord(mode == .hold ? hold : click)
        }
        var seen = Set<String>()
        for rule in rules {
            guard !rule.app.isEmpty, !rule.app.contains(where: \.isWhitespace),
                  seen.insert(rule.app.lowercased()).inserted else {
                throw Problem("应用标识不能为空、包含空格或重复。")
            }
        }
        for rule in rules + [global] where rule.mode == .custom {
            _ = try Chord(rule.back)
            _ = try Chord(rule.forward)
        }
    }

    static func read(_ url: URL) throws -> Config {
        let config = try JSONDecoder().decode(Self.self, from: Data(contentsOf: url))
        try config.validate()
        return config
    }

    func write(_ url: URL) throws {
        try validate()
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(self).write(to: url, options: .atomic)
    }
}

struct Router {
    enum Output: Equatable {
        case start(Chord), release, perform(Action)
    }
    let config: Config
    private(set) var deadline: UInt64?
    private(set) var holding = false
    private var captured = Set<Int>()

    init(_ config: Config) { self.config = config }

    mutating func press(_ button: Int, at time: UInt64, app: String) -> (Bool, [Output]) {
        if captured.contains(button) { return (true, []) }
        if button == 2 && config.middle {
            captured.insert(button)
            switch config.mode {
            case .both: deadline = time + UInt64(config.threshold) * 1_000_000
            case .toggle: break
            case .hold:
                guard let chord = try? Chord(config.hold) else { return (true, []) }
                holding = true
                return (true, [.start(chord)])
            }
            return (true, [])
        }
        guard config.sides, button == 3 || button == 4 else { return (false, []) }
        let rule = config.rules.first { $0.app.caseInsensitiveCompare(app) == .orderedSame } ?? config.global
        guard let action = rule.action(app, forward: button == 4) else { return (false, []) }
        captured.insert(button)
        return (true, [.perform(action)])
    }

    mutating func tick(_ time: UInt64) -> [Output] {
        guard let deadline, time >= deadline, let chord = try? Chord(config.hold) else { return [] }
        self.deadline = nil
        holding = true
        return [.start(chord)]
    }

    mutating func lift(_ button: Int, at time: UInt64) -> (Bool, [Output]) {
        guard captured.remove(button) != nil else { return (false, []) }
        guard button == 2 else { return (true, []) }
        let pending = tick(time)
        deadline = nil
        if holding {
            holding = false
            return (true, pending + [.release])
        }
        guard config.mode != .hold else { return (true, []) }
        return (true, (try? Chord(config.click)).map { [.perform(.stroke($0))] } ?? [])
    }

    func owns(_ button: Int) -> Bool { captured.contains(button) }

    mutating func cancel() -> [Output] {
        let release = holding
        self = Router(config)
        return release ? [.release] : []
    }
}

struct ButtonWatch {
    private var firstSeen: [Int: UInt64] = [:]
    private var missing: [Int: UInt64] = [:]

    mutating func clear(_ button: Int) {
        firstSeen[button] = nil
        missing[button] = nil
    }

    mutating func expired(_ button: Int, down: Bool, now: UInt64) -> Bool {
        if firstSeen[button] == nil { firstSeen[button] = now }
        if now - firstSeen[button, default: now] >= 300_000_000_000 { return true }
        if down { missing[button] = nil }
        else if missing[button] == nil { missing[button] = now }
        return now - missing[button, default: now] >= 50_000_000
    }
}
