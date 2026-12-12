import AVFoundation

enum Cue: CaseIterable {
    case start, end

    func wave() -> Data {
        let rate = 48_000
        let notes: [(frequency: Double, delay: Int, length: Int, level: Double)]
        switch self {
        case .start: notes = [(740, 0, 105, 0.448), (988, 55, 125, 0.56)]
        case .end: notes = [(740, 0, 70, 0.364), (587, 38, 82, 0.308)]
        }
        let frames = notes.map { $0.delay + $0.length }.max()! * rate / 1000
        var samples = [Double](repeating: 0, count: frames)
        for note in notes {
            let count = note.length * rate / 1000
            let offset = note.delay * rate / 1000
            for frame in 0..<count {
                let time = Double(frame) / Double(rate)
                let progress = Double(frame) / Double(count - 1)
                let attack = 0.5 - 0.5 * cos(.pi * min(time / 0.005, 1))
                let fade = 0.5 + 0.5 * cos(.pi * progress)
                let phase = 2 * .pi * note.frequency * time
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

    func play(_ cue: Cue, volume: Double) {
        guard volume > 0 else { return }
        queue.async { [self] in
            if players[cue] == nil { players[cue] = try? AVAudioPlayer(data: cue.wave()) }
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
