import SwiftUI
import ServiceManagement
import UniformTypeIdentifiers

final class Controller: NSObject, NSApplicationDelegate, ObservableObject {
    private lazy var recordingMute = RecordingMute { [weak self] status in
        DispatchQueue.main.async { [weak self] in
            self?.muteStatus = status
            self?.refreshStatus()
        }
    }
    private lazy var monitor = Monitor(recordingMute: recordingMute)
    private var item: NSStatusItem!
    private var window: NSWindow?
    private let file = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("MouseChord/config.json")
    private var saved = Config()
    @Published private(set) var paused = false
    private var asleep = false
    private var permissionCheck: Timer?
    @Published var draft = Config()
    @Published var message = ""
    @Published var status = ""
    @Published var trusted = false
    @Published var login = false
    @Published var page = 0
    @Published var detected: WeTypeShortcuts?
    @Published private(set) var muteStatus = MuteStatus.off
    let supportsMute = SystemAudio.supportsInputDetection

    func detect() {
        detected = try? WeTypeShortcuts.local()
    }

    func preview(_ cue: Cue) {
        monitor.player.play(cue, style: draft.style, volume: draft.soundLevel)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        if FileManager.default.fileExists(atPath: file.path) {
            do { saved = try Config.read(file) }
            catch { message = "配置读取失败，已停用接管。\(error.localizedDescription)" }
        }
        draft = saved
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.target = self
        item.button?.action = #selector(statusClick)
        item.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.willSleepNotification, NSWorkspace.sessionDidResignActiveNotification] {
            center.addObserver(self, selector: #selector(sleepNow), name: name, object: nil)
        }
        for name in [NSWorkspace.didWakeNotification, NSWorkspace.sessionDidBecomeActiveNotification] {
            center.addObserver(self, selector: #selector(wake), name: name, object: nil)
        }
        restart()
        let event = NSAppleEventManager.shared().currentAppleEvent
        let atLogin = event?.eventID == kAEOpenApplication &&
            event?.paramDescriptor(forKeyword: keyAEPropData)?.enumCodeValue == keyAELaunchedAsLogInItem
        if !atLogin && !CommandLine.arguments.contains("--background") { settings() }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        settings()
        return false
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        if item != nil { checkAccess() }
    }

    func applicationWillTerminate(_ notification: Notification) {
        permissionCheck?.invalidate()
        monitor.stop()
        recordingMute.stop()
    }

    @objc private func sleepNow() {
        asleep = true
        permissionCheck?.invalidate()
        monitor.stop()
        recordingMute.configure(false)
    }
    @objc private func wake() { asleep = false; restart() }

    private var hasAccess: Bool { AXIsProcessTrusted() && CGPreflightPostEventAccess() }
    private var mouseEnabled: Bool { saved.middle || saved.sides }
    var needsAccess: Bool { !trusted && (mouseEnabled || draft.middle || draft.sides) }

    private func checkAccess() {
        if trusted != hasAccess { restart() }
    }

    @objc func openAccessibility() {
        checkAccess()
        guard let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"),
              NSWorkspace.shared.open(url) else {
            let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true]
            _ = AXIsProcessTrustedWithOptions(options as CFDictionary)
            message = "请打开系统设置 → 隐私与安全性 → 辅助功能。"
            return
        }
    }

    @objc func restart() {
        permissionCheck?.invalidate()
        permissionCheck = nil
        monitor.stop()
        trusted = hasAccess
        if !trusted && !paused && !asleep && mouseEnabled {
            let timer = Timer(timeInterval: 0.75, repeats: true) { [weak self] _ in
                self?.checkAccess()
            }
            RunLoop.main.add(timer, forMode: .common)
            permissionCheck = timer
        }
        login = SMAppService.mainApp.status == .enabled
        NSApp.setActivationPolicy(saved.hidden ? .accessory : .regular)
        item.isVisible = !saved.menuHidden
        if !paused && !asleep && trusted { monitor.start(saved) }
        recordingMute.configure(!paused && !asleep && saved.autoMute && supportsMute)
        refreshStatus()
    }

    private func refreshStatus() {
        if muteStatus == .failed { status = "请检查系统静音" }
        else if paused { status = "已暂停" }
        else if mouseEnabled && !trusted { status = "等待辅助功能授权" }
        else if muteStatus == .muted { status = "录音中 · 已静音" }
        else if !mouseEnabled && saved.autoMute {
            status = supportsMute ? muteStatus.label : "系统不支持录音检测"
        }
        else if !mouseEnabled { status = "待启用" }
        else if !monitor.active { status = "监听未启动，请重新检测" }
        else { status = [saved.middle ? "中键" : nil, saved.sides ? "侧键" : nil]
            .compactMap { $0 }.joined(separator: " · ") + " 已启用" }
        item.button?.image = NSImage(systemSymbolName: paused ? "pause.circle" : "computermouse",
                                     accessibilityDescription: "MouseChord")
        item.button?.toolTip = "MouseChord · \(status) · 单击设置，右键菜单"
    }

    @objc private func statusClick() {
        guard let button = item.button else { return }
        guard NSApp.currentEvent?.type == .rightMouseUp ||
                NSApp.currentEvent?.modifierFlags.contains(.control) == true else {
            settings()
            return
        }
        checkAccess()
        refreshStatus()
        let menu = NSMenu()
        menu.addItem(withTitle: status, action: nil, keyEquivalent: "")
        if mouseEnabled && !trusted {
            menu.addItem(withTitle: "去授权辅助功能…", action: #selector(openAccessibility), keyEquivalent: "").target = self
        }
        menu.addItem(.separator())
        for (title, action, key) in [("设置…", #selector(settings), ","),
                                    (paused ? "恢复接管" : "暂停接管", #selector(toggle), ""),
                                    ("重新检测权限与监听", #selector(restart), ""),
                                    ("退出 MouseChord", #selector(quit), "q")] {
            menu.addItem(withTitle: title, action: action, keyEquivalent: key).target = self
        }
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.minY), in: button)
    }

    @objc func toggle() { paused.toggle(); restart() }
    @objc func quit() { NSApp.terminate(nil) }

    var changed: Bool { draft != saved }
    var listening: Bool {
        if paused || asleep { return false }
        if mouseEnabled { return trusted && monitor.active }
        return muteStatus == .idle || muteStatus == .muted
    }

    func revert() {
        draft = saved
        message = ""
    }

    @objc private func settings() {
        checkAccess()
        detect()
        refreshStatus()
        if window == nil {
            let panel = NSWindow(contentViewController: NSHostingController(rootView: Settings(model: self)))
            panel.title = "MouseChord"
            panel.styleMask = [.titled, .closable, .miniaturizable]
            panel.isReleasedWhenClosed = false
            panel.center()
            window = panel
        }
        NSApp.activate(ignoringOtherApps: true)
        if window?.isMiniaturized == true { window?.deminiaturize(nil) }
        window?.makeKeyAndOrderFront(nil)
    }

    func save() {
        do {
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(),
                                                    withIntermediateDirectories: true)
            try draft.write(file)
            saved = draft
            restart()
            message = "已保存"
        } catch { message = error.localizedDescription }
    }

    func setLogin(_ enabled: Bool) {
        do {
            if enabled { try SMAppService.mainApp.register() }
            else { try SMAppService.mainApp.unregister() }
            message = SMAppService.mainApp.status == .requiresApproval ? "请在系统设置的登录项中批准。" : ""
        } catch { message = error.localizedDescription }
        login = SMAppService.mainApp.status == .enabled
    }

    func transfer(importing: Bool) {
        let panel: NSSavePanel = importing ? NSOpenPanel() : NSSavePanel()
        panel.allowedContentTypes = [.json]
        panel.nameFieldStringValue = "MouseChord.json"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            if importing {
                draft = try Config.read(url)
                message = "已载入，请核对后保存。"
            } else {
                try draft.write(url)
                message = "已导出当前设置"
            }
        } catch { message = error.localizedDescription }
    }
}

@main
enum MouseChord {
    static func main() {
        let application = NSApplication.shared
        let controller = Controller()
        application.delegate = controller
        withExtendedLifetime(controller) { application.run() }
    }
}
