import CoreAudio
import Foundation

private final class TestAudio: RecordingAudio {
    var defaultOutput: String? = "speaker"
    var devices = ["speaker": false, "headset": false]
    var writable = true
    var delayed = false
    var writes: [String] = []
    private var processID: AudioObjectID? = 10
    private(set) var processLookups = 0
    var inputProcess: AudioObjectID? {
        get { processLookups += 1; return processID }
        set { processID = newValue }
    }
    var outputID: AudioObjectID? = 20
    var input = RecordingInput.idle
    var listeners: [UInt32: () -> Void] = [:]

    func inputState(_ process: AudioObjectID?) -> RecordingInput {
        guard let process, process == processID else { return .unavailable }
        return input
    }

    func observe(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector,
                 on queue: DispatchQueue, changed: @escaping () -> Void) -> (() -> Void)? {
        listeners[selector] = { queue.async { changed() } }
        return { [weak self] in self?.listeners[selector] = nil }
    }

    func muted(_ device: String) -> Bool? { devices[device] }

    func setMuted(_ value: Bool, on device: String) -> Bool {
        guard writable, devices[device] != nil else { return false }
        writes.append("\(device) \(value)")
        if !delayed { devices[device] = value }
        return true
    }
}

extension Checks {
    static func checkRecordingMute() throws {
        var config = Config()
        let legacy = try JSONEncoder().encode(config)
        let decoded = try JSONDecoder().decode(Config.self, from: legacy)
        precondition(!decoded.autoMute)
        config.autoMute = true
        let saved = try JSONDecoder().decode(Config.self, from: JSONEncoder().encode(config))
        precondition(saved.autoMute && !saved.middle && !saved.sides)
        config.autoMute = false
        precondition(config == decoded)

        for initial in [false, true] {
            for writable in [false, true] {
                for input in [RecordingInput.unavailable, .idle, .active] {
                    let audio = TestAudio()
                    audio.devices["speaker"] = initial
                    audio.writable = writable
                    var session = MuteSession()
                    session.update(input: input, enabled: false, now: 0, output: audio)
                    precondition(audio.writes.isEmpty)
                    for tick in 1...3 { session.update(input: input, enabled: true, now: Double(tick), output: audio) }
                    let shouldMute = !initial && writable && input == .active
                    precondition(audio.writes.count == (shouldMute ? 1 : 0))
                    precondition(audio.devices["speaker"] == (initial || shouldMute))
                    for tick in 4...6 { session.update(input: .idle, enabled: true, now: Double(tick), output: audio) }
                    precondition(audio.devices["speaker"] == initial && !session.needsRestore)
                    precondition(audio.writes.count == (shouldMute ? 2 : 0))
                }
            }
        }

        let audio = TestAudio()
        var session = MuteSession()
        func update(_ time: Double, _ input: RecordingInput = .active, enabled: Bool = true) {
            session.update(input: input, enabled: enabled, now: time, output: audio)
        }
        session.allowStartSoundUntil = 0.21
        update(0)
        update(0.2)
        precondition(audio.writes.isEmpty)
        update(0.22)
        update(0.23)
        precondition(session.status == .muted)
        audio.defaultOutput = "headset"
        update(0.3)
        update(0.4)
        precondition(audio.devices == ["speaker": false, "headset": true])
        audio.devices["headset"] = false
        update(0.5)
        precondition(session.status == .overridden)
        audio.devices["headset"] = true
        update(0.6)
        update(0.7, .idle)
        precondition(audio.writes == ["speaker true", "speaker false", "headset true"])
        precondition(audio.devices["headset"] == true)

        audio.defaultOutput = "speaker"
        audio.delayed = true
        update(1)
        update(1.01, .idle)
        precondition(session.needsRestore)
        audio.devices["speaker"] = true
        audio.delayed = false
        update(1.1, .idle)
        update(1.2, .idle)
        precondition(!session.needsRestore && audio.devices["speaker"] == false)
        update(2)
        update(2.1)
        audio.devices["speaker"] = nil
        update(2.2, .unavailable)
        precondition(session.status == .restoring)
        audio.devices["speaker"] = true
        audio.writable = false
        update(2.3, .unavailable)
        audio.writable = true
        update(2.7, .unavailable)
        update(2.8, .unavailable)
        precondition(!session.needsRestore && audio.devices["speaker"] == false)
        update(3)
        update(3.2)
        update(303)
        update(304)
        precondition(session.status == .timedOut && audio.devices["speaker"] == false)
        update(305, .idle)
        update(306)
        update(307, enabled: false)
        update(308, enabled: false)
        precondition(!session.needsRestore && audio.devices["speaker"] == false)
        update(310)
        audio.devices["speaker"] = nil
        update(311, .idle)
        update(317, .idle)
        precondition(!session.needsRestore && session.status == .failed)
        audio.devices["speaker"] = true
        update(318, .idle)
        precondition(audio.devices["speaker"] == true)
        update(319)
        update(320, .idle)
        precondition(session.status == .idle && audio.devices["speaker"] == true)
        audio.devices["speaker"] = false
        update(321)
        update(322)
        audio.delayed = true
        update(323, .idle)
        let requests = audio.writes.count
        update(324, .idle)
        precondition(audio.writes.count == requests)
        audio.devices["speaker"] = false
        update(325, .idle)
        precondition(session.status == .idle && !session.needsRestore)
        checkMuteLifecycle()
        for process: AudioObjectID? in [10, nil] {
            checkMissedInputNotifications(process: process)
        }
    }

    private static func checkMissedInputNotifications(process: AudioObjectID?) {
        let audio = TestAudio()
        audio.inputProcess = process
        let restored = DispatchSemaphore(value: 0)
        var started = false
        let mute = RecordingMute(audio: audio) { status in
            switch status {
            case .idle, .unavailable:
                if started {
                    precondition(status == .idle)
                    restored.signal()
                } else {
                    started = true
                    audio.inputProcess = 10
                    audio.input = .active
                }
            case .muted:
                audio.inputProcess = 11
                audio.input = .idle
            default: break
            }
        }
        mute.configure(true)
        let result = restored.wait(timeout: .now() + 0.9)
        mute.stop()
        precondition(result == .success, "Missed audio notifications delayed mute or restore")
        precondition(audio.writes == ["speaker true", "speaker false"])
        precondition(audio.processLookups == (process == nil ? 3 : 2))
        precondition(audio.listeners.isEmpty)
    }

    private static func checkMuteLifecycle() {
        let audio = TestAudio()
        let idle = DispatchSemaphore(value: 0)
        let muted = DispatchSemaphore(value: 0)
        let end = DispatchSemaphore(value: 0)
        let mute = RecordingMute(audio: audio) { status in
            if status == .idle { idle.signal() }
            if status == .muted { muted.signal() }
        }
        mute.configure(true)
        precondition(idle.wait(timeout: .now() + 2) == .success)
        let inputChanged = audio.listeners[kAudioProcessPropertyIsRunningInput]!
        mute.cue(.start, style: .wood) {}
        audio.input = .active
        inputChanged()
        precondition(muted.wait(timeout: .now() + 2) == .success)
        mute.cue(.end, style: .wood) {
            precondition(audio.devices["speaker"] == false)
            end.signal()
        }
        precondition(end.wait(timeout: .now() + 0.05) == .timedOut)
        audio.input = .idle
        inputChanged()
        precondition(end.wait(timeout: .now() + 2) == .success)
        audio.input = .active
        inputChanged()
        precondition(muted.wait(timeout: .now() + 2) == .success)
        mute.stop()
        precondition(audio.listeners.isEmpty && audio.devices["speaker"] == false)
        precondition(audio.writes == ["speaker true", "speaker false", "speaker true", "speaker false"])
    }
}
