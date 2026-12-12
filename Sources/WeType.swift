import Foundation

struct WeTypeShortcuts {
    let click: String
    let hold: String
    let enabled: Bool

    static func local() throws -> Self {
        let url = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("WeType/mmkv/wetype.settings")
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        guard let data = try handle.read(upToCount: 1_048_576) else { throw invalid }
        return try decode(data)
    }

    private static let invalid = Problem("未识别微信输入法快捷键，请手动填写。")

    private struct Reader {
        var bytes: Data.SubSequence

        mutating func number() throws -> Int {
            var result = 0
            for shift in stride(from: 0, through: 28, by: 7) {
                guard let byte = bytes.popFirst() else { throw invalid }
                result |= Int(byte & 127) << shift
                if byte < 128 { return result }
            }
            throw invalid
        }

        mutating func block() throws -> Data.SubSequence {
            let count = try number()
            guard count <= bytes.count else { throw invalid }
            defer { bytes = bytes.dropFirst(count) }
            return bytes.prefix(count)
        }
    }

    static func decode(_ data: Data) throws -> Self {
        let count = data.prefix(4).reversed().reduce(0) { ($0 << 8) | Int($1) }
        guard count > 0, count <= data.count - 4 else { throw invalid }
        var reader = Reader(bytes: data.dropFirst(4).prefix(count))
        _ = try reader.number()
        var values: [String: Data] = [:]
        while !reader.bytes.isEmpty {
            let key = String(decoding: try reader.block(), as: UTF8.self)
            let value = try reader.block()
            if key.hasPrefix("voiceToggle") || key.hasPrefix("voicePTT") || key == "voiceRecorderShortcut_enabled" {
                values[key] = value.isEmpty ? nil : Data(value)
            }
        }
        func shortcut(_ prefix: String) throws -> String {
            guard values[prefix + "_tapCount"] == Data([1]),
                  let record = values[prefix + "_keyCodes"] else { throw invalid }
            var field = Reader(bytes: record[...])
            let payload = try field.block()
            guard field.bytes.isEmpty, payload.count <= 128,
                  let codes = try? JSONDecoder().decode([UInt16].self, from: Data(payload)),
                  !codes.isEmpty else { throw invalid }
            let names = Chord.modifiers.merging(Chord.keys) { first, _ in first }
            let text = try codes.map { code in
                guard let name = names.first(where: { $0.value == code })?.key else { throw invalid }
                return name
            }.joined(separator: "+")
            _ = try Chord(text)
            return text
        }
        let click = try shortcut("voiceToggleShortcut")
        let hold = try shortcut("voicePTTShortcut")
        guard try Chord(click) != Chord(hold) else { throw invalid }
        let enabled = ["voiceToggleHotKey", "voicePTTHotKey", "voiceRecorderShortcut_enabled"]
            .allSatisfy { values[$0] == Data([1]) }
        return Self(click: click, hold: hold, enabled: enabled)
    }
}
