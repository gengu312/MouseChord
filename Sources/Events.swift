import AppKit

final class Emitter {
    private let send: (CGEvent, CGEventTapLocation) -> Void
    private var releases: [CGEvent] = []
    private var releaseLocation = CGEventTapLocation.cgSessionEventTap
    private let source = CGEventSource(stateID: .privateState)

    init(send: @escaping (CGEvent, CGEventTapLocation) -> Void = { $0.post(tap: $1) }) {
        self.send = send
    }

    private func modifier(_ code: UInt16) -> CGEventFlags? {
        switch code {
        case 54, 55: return [.maskCommand, CGEventFlags(rawValue: code == 54 ? 0x10 : 0x08)]
        case 56, 60: return [.maskShift, CGEventFlags(rawValue: code == 60 ? 0x04 : 0x02)]
        case 58, 61: return [.maskAlternate, CGEventFlags(rawValue: code == 61 ? 0x40 : 0x20)]
        case 59, 62: return [.maskControl, CGEventFlags(rawValue: code == 62 ? 0x2000 : 0x01)]
        case 63: return .maskSecondaryFn
        default: return nil
        }
    }

    private func begin(_ chord: Chord, at location: CGEventTapLocation) {
        guard releases.isEmpty else { return }
        var downs: [CGEvent] = []
        var ups: [CGEvent] = []
        var flags: CGEventFlags = []
        for code in chord.codes {
            guard let down = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: true),
                  let up = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: false)
            else { return }
            up.flags = flags
            if let flag = modifier(code) {
                flags.insert(flag)
                down.type = .flagsChanged
                up.type = .flagsChanged
            }
            down.flags = flags
            downs.append(down)
            ups.append(up)
        }
        releases = ups.reversed()
        releaseLocation = location
        downs.forEach { send($0, location) }
    }

    func release() {
        for event in releases {
            event.timestamp = DispatchTime.now().uptimeNanoseconds
            send(event, releaseLocation)
        }
        releases.removeAll()
    }

    func run(_ outputs: [Router.Output], button: Int) {
        let location: CGEventTapLocation = button == 2 ? .cghidEventTap : .cgSessionEventTap
        for output in outputs {
            switch output {
            case .start(let chord): begin(chord, at: location)
            case .release: release()
            case .perform(let action):
                guard releases.isEmpty else { continue }
                switch action {
                case .stroke(let chord):
                    begin(chord, at: location)
                    release()
                case .swipe(let forward):
                    guard let type = CGEventType(rawValue: UInt32(NSEvent.EventType.gesture.rawValue)),
                          let kind = CGEventField(rawValue: 110), let direction = CGEventField(rawValue: 115),
                          let phase = CGEventField(rawValue: 132),
                          let start = CGEvent(source: source), let end = CGEvent(source: source)
                    else { continue }
                    for event in [start, end] {
                        event.type = type
                        event.setIntegerValueField(kind, value: 16)
                    }
                    start.setIntegerValueField(direction, value: forward ? 8 : 4)
                    start.setIntegerValueField(phase, value: 1)
                    end.setIntegerValueField(phase, value: 4)
                    send(start, location)
                    send(end, location)
                }
            }
        }
    }
}

final class Monitor {
    private var tap: CFMachPort?
    private var source: CFRunLoopSource?
    private var router = Router(Config())
    private let emitter = Emitter()
    private let recordingMute: RecordingMute
    let player = CuePlayer()
    private var cues = CueState()
    private var watchdog: Timer?
    private var watch = ButtonWatch()
    var active: Bool { tap.map { CGEvent.tapIsEnabled(tap: $0) } ?? false }

    init(recordingMute: RecordingMute) {
        self.recordingMute = recordingMute
    }

    func start(_ config: Config) {
        stop()
        router = Router(config)
        guard config.middle || config.sides else { return }
        let types: [CGEventType] = [.otherMouseDown, .otherMouseUp, .otherMouseDragged]
        let mask = types.reduce(CGEventMask(0)) { $0 | (1 << $1.rawValue) }
        guard let port = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap,
            options: .defaultTap, eventsOfInterest: mask, callback: { _, type, event, context in
                guard let context else { return Unmanaged.passUnretained(event) }
                let monitor = Unmanaged<Monitor>.fromOpaque(context).takeUnretainedValue()
                return monitor.handle(type, event) ? nil : Unmanaged.passUnretained(event)
            }, userInfo: Unmanaged.passUnretained(self).toOpaque()) else { return }
        tap = port
        source = CFMachPortCreateRunLoopSource(nil, port, 0)
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: port, enable: true)
    }

    func stop() {
        reset()
        cues = CueState()
        if let tap { CFMachPortInvalidate(tap) }
        if let source { CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes) }
        tap = nil
        source = nil
    }

    private func reset() {
        watchdog?.invalidate()
        watchdog = nil
        watch = ButtonWatch()
        emitter.run(router.cancel(), button: 2)
        emitter.release()
    }

    private func dispatch(_ outputs: [Router.Output], button: Int) {
        let level = router.config.soundLevel
        guard button == 2, level > 0, !outputs.isEmpty else {
            emitter.run(outputs, button: button)
            return
        }
        let now = ProcessInfo.processInfo.systemUptime
        let keyAge = CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: .keyDown)
        emitter.run(outputs, button: button)
        for output in outputs {
            if let cue = cues.next(output, now: now, keyAge: keyAge), cue.enabled(in: router.config) {
                let style = router.config.style
                recordingMute.cue(cue, style: style) { [player] in
                    player.play(cue, style: style, volume: level)
                }
            }
        }
    }

    private func handle(_ type: CGEventType, _ event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            reset()
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return false
        }
        let button = Int(event.getIntegerValueField(.mouseEventButtonNumber))
        if type == .otherMouseDragged { return router.owns(button) }
        let result: (Bool, [Router.Output])
        if type == .otherMouseDown {
            let id = NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? ""
            result = router.press(button, at: event.timestamp, app: id)
            if result.0 && watchdog == nil {
                let timer = Timer(timeInterval: 0.01, repeats: true) { [weak self] _ in self?.check() }
                watchdog = timer
                RunLoop.main.add(timer, forMode: .common)
            }
        } else {
            result = router.lift(button, at: event.timestamp)
        }
        watch.clear(button)
        dispatch(result.1, button: button)
        return result.0
    }

    private func check() {
        let buttons = (2...4).filter { router.owns($0) }
        guard !buttons.isEmpty, active else { reset(); return }
        for button in buttons {
            guard let number = CGMouseButton(rawValue: UInt32(button)) else { continue }
            let down = CGEventSource.buttonState(.hidSystemState, button: number)
            let now = DispatchTime.now().uptimeNanoseconds
            if watch.expired(button, down: down, now: now) {
                watch.clear(button)
                if button == 2 { reset(); return }
                _ = router.lift(button, at: now)
            } else if button == 2 && down { dispatch(router.tick(now), button: button) }
        }
    }
}
