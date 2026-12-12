import AppKit
import CoreAudio

final class SystemAudio: RecordingAudio {
    private let system = AudioObjectID(kAudioObjectSystemObject)
    private let weType = "com.tencent.inputmethod.wetype"

    static var supportsInputDetection: Bool {
        var property = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyTranslatePIDToProcessObject,
            mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        return AudioObjectHasProperty(AudioObjectID(kAudioObjectSystemObject), &property)
    }

    private func address(_ selector: AudioObjectPropertySelector) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector,
            mScope: selector == kAudioDevicePropertyMute ? kAudioDevicePropertyScopeOutput : kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain)
    }

    private func number(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector,
                        qualifier: UnsafeRawPointer? = nil, length: UInt32 = 0) -> UInt32? {
        var property = address(selector)
        var result: UInt32 = 0
        var size = UInt32(MemoryLayout.size(ofValue: result))
        guard AudioObjectGetPropertyData(id, &property, length, qualifier, &size, &result) == noErr,
              size == MemoryLayout<UInt32>.size else { return nil }
        return result
    }

    private func string(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector) -> String? {
        var property = address(selector)
        var value: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout.size(ofValue: value))
        guard AudioObjectGetPropertyData(id, &property, 0, nil, &size, &value) == noErr,
              let value else { return nil }
        return value.takeRetainedValue() as String
    }

    var inputProcess: AudioObjectID? {
        for app in NSRunningApplication.runningApplications(withBundleIdentifier: weType) {
            var pid = app.processIdentifier
            if let process = number(system, kAudioHardwarePropertyTranslatePIDToProcessObject,
                                    qualifier: &pid, length: UInt32(MemoryLayout<pid_t>.size)),
               process != kAudioObjectUnknown, string(process, kAudioProcessPropertyBundleID) == weType {
                return process
            }
        }
        return nil
    }

    func inputState(_ process: AudioObjectID?) -> RecordingInput {
        guard let process, string(process, kAudioProcessPropertyBundleID) == weType,
              let running = number(process, kAudioProcessPropertyIsRunningInput) else { return .unavailable }
        return running == 1 ? .active : .idle
    }

    var outputID: AudioObjectID? {
        guard let device = number(system, kAudioHardwarePropertyDefaultOutputDevice),
              device != kAudioObjectUnknown else { return nil }
        return device
    }

    var defaultOutput: String? { outputID.flatMap { string($0, kAudioDevicePropertyDeviceUID) } }

    private func resolve(_ device: String) -> AudioObjectID? {
        var uid = device as CFString
        let id = withUnsafePointer(to: &uid) {
            number(system, kAudioHardwarePropertyTranslateUIDToDevice,
                   qualifier: $0, length: UInt32(MemoryLayout<CFString>.size))
        }
        guard let id, id != kAudioObjectUnknown, string(id, kAudioDevicePropertyDeviceUID) == device else { return nil }
        return id
    }

    func muted(_ device: String) -> Bool? {
        guard let id = resolve(device), let value = number(id, kAudioDevicePropertyMute) else { return nil }
        return value != 0
    }

    func setMuted(_ value: Bool, on device: String) -> Bool {
        var property = address(kAudioDevicePropertyMute)
        var writable = DarwinBoolean(false)
        guard let id = resolve(device), !value || id == outputID,
              AudioObjectIsPropertySettable(id, &property, &writable) == noErr, writable.boolValue,
              number(id, kAudioDevicePropertyMute) == (value ? 0 : 1) else { return false }
        var flag: UInt32 = value ? 1 : 0
        return AudioObjectSetPropertyData(id, &property, 0, nil, UInt32(MemoryLayout<UInt32>.size), &flag) == noErr
    }

    func observe(_ id: AudioObjectID, _ selector: AudioObjectPropertySelector,
                 on queue: DispatchQueue, changed: @escaping () -> Void) -> (() -> Void)? {
        var property = address(selector)
        let listener: AudioObjectPropertyListenerBlock = { _, _ in changed() }
        guard AudioObjectAddPropertyListenerBlock(id, &property, queue, listener) == noErr else { return nil }
        return { AudioObjectRemovePropertyListenerBlock(id, &property, queue, listener) }
    }
}
