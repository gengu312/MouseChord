import AVFoundation

enum SoundStyle: String, Codable, CaseIterable {
    case classic, wood, chime, drop
}

enum Cue: CaseIterable {
    case start, end

    func enabled(in config: Config) -> Bool {
        config.soundLevel > 0 && (self == .start ? config.playStart : config.playEnd)
    }

    private typealias Note = (frequency: Double, delay: Int, length: Int, level: Double)

    private func notes(for style: SoundStyle) -> [Note] {
        let notes: [Note]
        switch (style, self) {
        case (.classic, .start): notes = [(740, 0, 105, 0.448), (988, 55, 125, 0.56)]
        case (.classic, .end): notes = [(740, 0, 70, 0.364), (587, 38, 82, 0.308)]
        case (.wood, .start): notes = [(554, 0, 115, 0.55), (1420, 0, 45, 0.21), (2350, 0, 19, 0.09)]
        case (.wood, .end): notes = [(370, 0, 125, 0.54), (950, 0, 49, 0.2), (1570, 0, 21, 0.09)]
        case (.chime, .start): notes = [(880, 0, 285, 0.3), (1764, 0, 125, 0.07), (1319, 70, 255, 0.26)]
        case (.chime, .end): notes = [(784, 0, 220, 0.27), (1572, 0, 95, 0.06), (523, 60, 235, 0.32)]
        case (.drop, .start): notes = [(470, 0, 150, 0.53)]
        case (.drop, .end): notes = [(760, 0, 145, 0.43)]
        }
        return notes
    }

    func duration(style: SoundStyle) -> TimeInterval {
        Double(notes(for: style).map { $0.delay + $0.length }.max()!) / 1000
    }

    func wave(style: SoundStyle = .classic) -> Data {
        let rate = 48_000
        let frames = Int((duration(style: style) * Double(rate)).rounded())
        var samples = [Double](repeating: 0, count: frames)
        for note in notes(for: style) {
            let count = note.length * rate / 1000
            let offset = note.delay * rate / 1000
            for frame in 0..<count {
                let time = Double(frame) / Double(rate)
                let progress = Double(frame) / Double(count - 1)
                let attack = 0.5 - 0.5 * cos(.pi * min(time / (style == .wood ? 0.001 : 0.005), 1))
                let fade = 0.5 + 0.5 * cos(.pi * progress)
                let sweep = style == .drop ? (self == .start ? 1850.0 : -1450.0) : 0
                let phase = 2 * .pi * (note.frequency + sweep * time) * time
                samples[offset + frame] += note.level * attack * fade * sin(phase)
            }
        }
        var data = Data("RIFF".utf8)
        func append<Number: FixedWidthInteger>(_ value: Number) {
            withUnsafeBytes(of: value.littleEndian) { data.append(contentsOf: $0) }
        }
        append(UInt32(36 + frames * 2))
        data.append(contentsOf: "WAVEfmt ".utf8)
        append(UInt32(16))
        append(UInt16(1))
        append(UInt16(1))
        append(UInt32(rate))
        append(UInt32(rate * 2))
        append(UInt16(2))
        append(UInt16(16))
        data.append(contentsOf: "data".utf8)
        append(UInt32(frames * 2))
        for sample in samples {
            append(Int16(clamping: Int((sample * 32767).rounded())))
        }
        return data
    }
}

final class CuePlayer {
    private let queue = DispatchQueue(label: "MouseChord.cues", qos: .userInitiated)
    private var players: [Cue: AVAudioPlayer] = [:]
    private var currentStyle: SoundStyle?

    func play(_ cue: Cue, style: SoundStyle, volume: Double) {
        guard volume > 0 else { return }
        queue.async { [self] in
            if currentStyle != style {
                players.removeAll()
                currentStyle = style
            }
            if players[cue] == nil { players[cue] = try? AVAudioPlayer(data: cue.wave(style: style)) }
            guard let player = players[cue] else { return }
            player.currentTime = 0
            player.volume = Float(volume)
            player.play()
        }
    }
}

struct CueState {
    private var lastStart: TimeInterval?

    mutating func next(_ output: Router.Output, now: TimeInterval, keyAge: TimeInterval) -> Cue? {
        switch output {
        case .start:
            lastStart = nil
            return .start
        case .release:
            lastStart = nil
            return .end
        case .perform(.stroke):
            if let lastStart, now - keyAge <= lastStart + 0.08 {
                self.lastStart = nil
                return .end
            }
            lastStart = now
            return .start
        case .perform(.swipe):
            return nil
        }
    }
}
