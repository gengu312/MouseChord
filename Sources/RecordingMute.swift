import CoreAudio
import Foundation

protocol MuteOutput {
    var defaultOutput: String? { get }
    func muted(_ device: String) -> Bool?
    func setMuted(_ value: Bool, on device: String) -> Bool
}

enum RecordingInput: Equatable {
    case unavailable, idle, active
}

enum MuteStatus: Equatable {
    case off, unavailable, idle, starting, muted, alreadyMuted, overridden, unsupported, timedOut, restoring, failed
}

struct MuteSession {
    private struct Change {
        let requested: TimeInterval
        var confirmed = false
        var restoringSince: TimeInterval?
        var lastRestore: TimeInterval?
        var restoreAccepted = false
    }

    private var changes: [String: Change] = [:]
    private var untouched: [String: MuteStatus] = [:]
    private var started: TimeInterval?
    private(set) var status = MuteStatus.off
    private var restoreFailed = false
    var needsRestore: Bool { !changes.isEmpty }
    var allowStartSoundUntil: TimeInterval = 0

    mutating func update(input: RecordingInput, enabled: Bool, now: TimeInterval, output: MuteOutput) {
        let recording = enabled && input == .active
        if !recording {
            started = nil
            untouched.removeAll()
            if !enabled { allowStartSoundUntil = 0 }
        } else if started == nil {
            restoreFailed = false
            started = now
        }
        let expired = started.map { now - $0 >= 300 } ?? false
        let target = recording && !expired ? output.defaultOutput : nil
        for device in Array(changes.keys) where device != target || changes[device]?.restoringSince != nil {
            restore(device, now: now, output: output)
        }
        if !recording {
            if needsRestore { status = .restoring }
            else if restoreFailed { status = .failed }
            else if !enabled { status = .off }
            else { status = input == .idle ? .idle : .unavailable }
            return
        }
        guard !expired else { status = .timedOut; return }
        guard let device = target else { status = .unsupported; return }
        if let change = changes[device] {
            guard change.restoringSince == nil else { status = .restoring; return }
            switch output.muted(device) {
            case true:
                changes[device]?.confirmed = true
                status = .muted
            case false where change.confirmed || now - change.requested >= 0.5:
                changes[device] = nil
                status = change.confirmed ? .overridden : .unsupported
                untouched[device] = status
            default: status = .starting
            }
            return
        }
        if let skip = untouched[device] { status = skip; return }
        guard now >= allowStartSoundUntil else { status = .starting; return }
        guard let muted = output.muted(device) else { status = .unsupported; return }
        if muted {
            status = .alreadyMuted
            untouched[device] = status
        } else if output.setMuted(true, on: device) {
            changes[device] = Change(requested: now)
            status = .starting
        } else {
            status = .unsupported
            untouched[device] = status
        }
    }

    private mutating func restore(_ device: String, now: TimeInterval, output: MuteOutput) {
        guard var change = changes[device] else { return }
        if change.restoringSince == nil { change.restoringSince = now }
        let muted = output.muted(device)
        if muted == false && (change.confirmed || now - change.requested >= 0.5) {
            changes[device] = nil
            return
        }
        if let since = change.restoringSince, now - since >= 5 {
            changes[device] = nil
            restoreFailed = true
            return
        }
        if muted == true, !change.restoreAccepted, now - (change.lastRestore ?? -.infinity) >= 0.25 {
            change.confirmed = true
            change.lastRestore = now
            change.restoreAccepted = output.setMuted(false, on: device)
        }
        changes[device] = change
    }
}

protocol RecordingAudio: MuteOutput {
    var inputProcess: AudioObjectID? { get }
    var outputID: AudioObjectID? { get }
    func inputState(_ process: AudioObjectID?) -> RecordingInput
    func observe(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector,
                 on queue: DispatchQueue, changed: @escaping () -> Void) -> (() -> Void)?
}

final class RecordingMute {
    private let queue = DispatchQueue(label: "MouseChord.recordingMute", qos: .userInitiated)
    private let audio: RecordingAudio
    private var enabled = false
    private var session = MuteSession()
    private var listeners: [AudioObjectPropertySelector: (id: AudioObjectID, remove: () -> Void)] = [:]
    private var nextCheck: DispatchWorkItem?
    private var endSound: (expires: TimeInterval, play: () -> Void)?
    private let changed: (MuteStatus) -> Void
    private var now: TimeInterval { ProcessInfo.processInfo.systemUptime }

    init(audio: RecordingAudio = SystemAudio(), changed: @escaping (MuteStatus) -> Void) {
        self.audio = audio
        self.changed = changed
    }

    func configure(_ value: Bool) {
        queue.async { [self] in
            guard value != enabled else { return }
            enabled = value
            endSound = nil
            refresh()
        }
    }

    func cue(_ cue: Cue, style: SoundStyle, play: @escaping () -> Void) {
        queue.async { [self] in
            guard enabled else { play(); return }
            switch cue {
            case .start:
                endSound = nil
                session.allowStartSoundUntil = now + cue.duration(style: style) + 0.03
                play()
            case .end:
                if session.needsRestore {
                    endSound = (now + 1.5, play)
                } else {
                    play()
                }
            }
        }
    }

    func stop() {
        queue.sync {
            enabled = false
            endSound = nil
            refresh()
            let deadline = now + 0.6
            while session.needsRestore && now < deadline {
                Thread.sleep(forTimeInterval: 0.025)
                refresh()
            }
            nextCheck?.cancel()
            nextCheck = nil
        }
    }

    private func listen(_ id: AudioObjectID?, _ selector: AudioObjectPropertySelector) {
        guard listeners[selector]?.id != id else { return }
        listeners.removeValue(forKey: selector)?.remove()
        guard let id else { return }
        if let remove = audio.observe(id, selector, on: queue, changed: { [weak self] in self?.refresh() }) {
            listeners[selector] = (id, remove)
        }
    }

    private func readInput() -> RecordingInput {
        let selector = kAudioProcessPropertyIsRunningInput
        guard enabled else {
            listen(nil, selector)
            return .idle
        }
        if let process = listeners[selector]?.id {
            let state = audio.inputState(process)
            if state != .unavailable { return state }
        }
        let process = audio.inputProcess
        listen(process, selector)
        return audio.inputState(process)
    }

    private func refresh() {
        nextCheck?.cancel()
        nextCheck = nil
        let system = enabled ? AudioObjectID(kAudioObjectSystemObject) : nil
        listen(system, kAudioHardwarePropertyProcessObjectList)
        listen(system, kAudioHardwarePropertyDefaultOutputDevice)
        let input = readInput()
        listen(input == .active ? audio.outputID : nil, kAudioDevicePropertyMute)
        let previous = session.status
        session.update(input: input, enabled: enabled, now: now, output: audio)
        if session.status != previous { changed(session.status) }
        if let sound = endSound, !session.needsRestore || now >= sound.expires {
            endSound = nil
            if now < sound.expires { sound.play() }
        }
        guard enabled || session.needsRestore else { return }
        let work = DispatchWorkItem { [weak self] in self?.refresh() }
        nextCheck = work
        let interval: TimeInterval
        if session.status == .starting || session.status == .restoring {
            let remaining = session.allowStartSoundUntil - now
            interval = remaining > 0 ? min(remaining, 0.04) : 0.04
        } else if input == .unavailable {
            interval = 0.2
        } else {
            interval = 0.08
        }
        queue.asyncAfter(deadline: .now() + interval, execute: work)
    }
}
