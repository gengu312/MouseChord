import SwiftUI
import ServiceManagement
import UniformTypeIdentifiers

final class Controller: NSObject, NSApplicationDelegate, ObservableObject, NSMenuDelegate {
    private let monitor = Monitor()
    private var item: NSStatusItem!
    private var window: NSWindow?
    private let file = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("MouseChord/config.json")
    private var saved = Config()
    private var paused = false
    private var asleep = false
    @Published var draft = Config()
    @Published var message = ""
    @Published var status = ""
    @Published var trusted = false
    @Published var login = false
    @Published var page = 0

    func applicationDidFinishLaunching(_ notification: Notification) {
        if FileManager.default.fileExists(atPath: file.path) {
            do { saved = try Config.read(file) }
            catch { message = "配置读取失败，已停用接管。\(error.localizedDescription)" }
        }
        draft = saved
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        let menu = NSMenu()
        menu.delegate = self
        item.menu = menu
        let center = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.willSleepNotification, NSWorkspace.sessionDidResignActiveNotification] {
            center.addObserver(self, selector: #selector(sleepNow), name: name, object: nil)
        }
        for name in [NSWorkspace.didWakeNotification, NSWorkspace.sessionDidBecomeActiveNotification] {
            center.addObserver(self, selector: #selector(wake), name: name, object: nil)
        }
        restart()
    }

    func applicationWillTerminate(_ notification: Notification) { monitor.stop() }
    @objc private func sleepNow() { asleep = true; monitor.stop() }
    @objc private func wake() { asleep = false; restart() }

    @objc func restart() {
        monitor.stop()
        trusted = AXIsProcessTrusted() && CGPreflightPostEventAccess()
        login = SMAppService.mainApp.status == .enabled
        NSApp.setActivationPolicy(saved.hidden ? .accessory : .regular)
        if !paused && !asleep && trusted { monitor.start(saved) }
        refreshStatus()
    }

    private func refreshStatus() {
        if paused { status = "已暂停" }
        else if !saved.middle && !saved.sides { status = "待启用" }
        else if !trusted { status = "等待辅助功能授权" }
        else if !monitor.active { status = "监听未启动，请重新检测" }
        else { status = [saved.middle ? "中键" : nil, saved.sides ? "侧键" : nil]
            .compactMap { $0 }.joined(separator: " · ") + " 已启用" }
        item.button?.image = NSImage(systemSymbolName: paused ? "pause.circle" : "computermouse",
                                     accessibilityDescription: "MouseChord")
        item.button?.toolTip = "MouseChord · \(status)"
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        refreshStatus()
        menu.removeAllItems()
        menu.addItem(withTitle: status, action: nil, keyEquivalent: "")
        menu.addItem(.separator())
        for (title, action, key) in [("设置…", #selector(settings), ","),
                                    (paused ? "恢复接管" : "暂停接管", #selector(toggle), ""),
                                    ("重新检测权限与监听", #selector(restart), ""),
                                    ("退出 MouseChord", #selector(quit), "q")] {
            menu.addItem(withTitle: title, action: action, keyEquivalent: key).target = self
        }
    }

    @objc private func toggle() { paused.toggle(); restart() }
    @objc private func quit() { NSApp.terminate(nil) }

    @objc private func settings() {
        if window == nil {
            let panel = NSWindow(contentViewController: NSHostingController(rootView: Settings(model: self)))
            panel.title = "MouseChord"
            panel.styleMask = [.titled, .closable, .miniaturizable]
            panel.isReleasedWhenClosed = false
            panel.center()
            window = panel
        }
        NSApp.activate(ignoringOtherApps: true)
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
