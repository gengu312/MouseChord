import SwiftUI

struct Settings: View {
    @ObservedObject var model: Controller

    var body: some View {
        VStack(spacing: 14) {
            HStack {
                Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 36, height: 36)
                Text("MouseChord").font(.title2.bold())
                Spacer()
                Text(model.status).foregroundStyle(.secondary)
            }
            Picker("", selection: $model.page) {
                Text("中键语音").tag(0)
                Text("侧键导航").tag(1)
                Text("通用与权限").tag(2)
            }.pickerStyle(.segmented).labelsHidden()
            Form {
                switch model.page {
                case 0: voice
                case 1: navigation
                default: general
                }
            }.formStyle(.grouped)
            Divider()
            HStack {
                Text(model.message).font(.callout).lineLimit(2)
                Spacer()
                Button("保存并应用") { model.save() }.keyboardShortcut(.defaultAction)
            }
        }
        .toggleStyle(.switch)
        .padding(20)
        .frame(width: 580, height: 560)
        .onChange(of: model.draft) { _ in
            if model.message == "已保存" { model.message = "有未保存的更改" }
        }
    }

    @ViewBuilder private var voice: some View {
        Section {
            Toggle("接管滚轮中键", isOn: $model.draft.middle)
            Text("切换前请先停用闪电说的中键绑定，避免重复触发。").foregroundStyle(.secondary)
        }
        Section("微信输入法 · 本机识别") {
            HStack {
                if let found = model.detected {
                    VStack(alignment: .leading) {
                        Text("单击 \(found.click)　长按 \(found.hold)")
                        if !found.enabled { Text("请核对两项语音开关和全局生效设置。").foregroundStyle(.orange) }
                    }
                    Spacer()
                    Button("采用") {
                        model.draft.click = found.click
                        model.draft.hold = found.hold
                        model.message = "已填入，请核对后保存。"
                    }
                } else {
                    Text("未识别，请手动填写。").foregroundStyle(.secondary)
                    Spacer()
                }
                Button("刷新") { model.detect() }
            }
        }
        Section {
            TextField("单击 · 启动或结束语音", text: $model.draft.click)
            TextField("长按 · 按住说话", text: $model.draft.hold)
            Stepper("长按阈值　\(model.draft.threshold) 毫秒", value: $model.draft.threshold,
                    in: 100...1500, step: 25)
        }
        Section {
            HStack {
                Slider(value: $model.draft.soundLevel, in: 0...1, step: 0.05) {
                    Text("中键提示音")
                }
                Text(model.draft.soundLevel.formatted(.percent.precision(.fractionLength(0))))
                    .monospacedDigit().frame(width: 46)
                Button("试听开始") { model.preview(.start) }.disabled(model.draft.soundLevel == 0)
                Button("试听结束") { model.preview(.end) }.disabled(model.draft.soundLevel == 0)
            }
            Text("音量调至 0 即静音。提示音表示已发送中键指令，无法确认输入法的录音状态。").foregroundStyle(.secondary)
        }
    }

    @ViewBuilder private var navigation: some View {
        Section {
            Toggle("接管侧键 3 / 4", isOn: $model.draft.sides)
            Text("先停用 LinearMouse 的重叠规则。通用导航仅对部分应用模拟滑动，其余放行。").foregroundStyle(.secondary)
            RuleEditor(rule: $model.draft.global)
        }
        Section("前台应用优先 · 填写应用标识（Bundle ID）") {
            ForEach($model.draft.rules) { $rule in
                VStack {
                    HStack {
                        TextField("应用标识", text: $rule.app).labelsHidden()
                        Button(role: .destructive) {
                            model.draft.rules.removeAll { $0.id == rule.id }
                        } label: { Image(systemName: "minus.circle") }.buttonStyle(.plain)
                    }
                    RuleEditor(rule: $rule)
                }
            }
            Button("添加应用规则") { model.draft.rules.append(Rule()) }
        }
    }

    @ViewBuilder private var general: some View {
        Section("系统权限") {
            LabeledContent("辅助功能", value: model.trusted ? "已授权" : "请允许 MouseChord 控制电脑")
            HStack {
                Button("打开辅助功能设置") {
                    if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
                        NSWorkspace.shared.open(url)
                    }
                }
                Button("重新检测") { model.restart() }
            }
            Text("授权后重新检测，必要时退出再打开。无需麦克风权限。").foregroundStyle(.secondary)
        }
        Section {
            Toggle("隐藏 Dock 图标", isOn: $model.draft.hidden)
            Toggle("登录时启动（立即生效）", isOn: Binding(get: { model.login }, set: model.setLogin))
        }
        Section("配置文件 · 不含登录项和权限") {
            HStack {
                Button("导入…") { model.transfer(importing: true) }
                Button("导出…") { model.transfer(importing: false) }
            }
        }
    }
}

private struct RuleEditor: View {
    @Binding var rule: Rule
    var body: some View {
        Picker("处理方式", selection: $rule.mode) {
            ForEach(Mode.allCases, id: \.self) { mode in Text(mode.title).tag(mode) }
        }
        if rule.mode == .custom {
            HStack {
                TextField("3 后退", text: $rule.back)
                TextField("4 前进", text: $rule.forward)
            }.textFieldStyle(.roundedBorder)
        }
    }
}
