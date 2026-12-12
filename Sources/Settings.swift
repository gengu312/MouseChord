import SwiftUI

struct Settings: View {
    @ObservedObject var model: Controller
    private let pages = [("中键语音", "mic"), ("声音", "waveform"),
                         ("侧键导航", "arrow.left.arrow.right"), ("通用与权限", "gearshape")]

    var body: some View {
        HStack(spacing: 0) {
            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 6) {
                    Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 38, height: 38)
                    Text("MouseChord").font(.headline)
                }.padding(.bottom, 18)
                ForEach(pages.indices, id: \.self) { index in
                    Button {
                        model.page = index
                    } label: {
                        HStack(spacing: 10) {
                            Image(systemName: pages[index].1).frame(width: 18)
                            Text(pages[index].0)
                            Spacer()
                        }
                        .padding(.horizontal, 12).frame(height: 34)
                        .foregroundStyle(model.page == index ? Color.white : .primary)
                        .background(model.page == index ? Color.indigo : .clear,
                                    in: RoundedRectangle(cornerRadius: 8))
                        .contentShape(Rectangle())
                    }.buttonStyle(.plain).accessibilityAddTraits(model.page == index ? .isSelected : [])
                }
                Spacer()
                HStack {
                    Circle().fill(model.listening ? Color.green : .orange).frame(width: 7, height: 7)
                    Text(model.status).font(.callout).fixedSize(horizontal: false, vertical: true)
                }.padding(.bottom, 6)
                HStack {
                    Button(model.paused ? "恢复接管" : "暂停接管") { model.toggle() }
                    Spacer()
                    Button { model.quit() } label: { Image(systemName: "power") }
                        .help("退出 MouseChord").accessibilityLabel("退出 MouseChord")
                }
            }.padding(.horizontal, 14).padding(.vertical, 20).frame(width: 176)
                .background(.thinMaterial)
            Divider()
            VStack(alignment: .leading, spacing: 0) {
                HStack {
                    Text(pages[model.page].0).font(.title2.bold())
                    Spacer()
                    if model.needsAccess && model.page != 3 {
                        Button(action: model.openAccessibility) {
                            Label("去授权辅助功能", systemImage: "hand.raised")
                        }
                        .buttonStyle(.borderedProminent)
                        .help("打开 MouseChord 开关。若已打开，请先关闭再打开。")
                    }
                }.padding(.horizontal, 22).padding(.top, 19)
                Form {
                    switch model.page {
                    case 0: voice
                    case 1: sounds
                    case 2: navigation
                    default: general
                    }
                }.formStyle(.grouped).scrollContentBackground(.hidden).id(model.page)
                Divider()
                HStack {
                    Text(model.message.isEmpty && model.changed ? "有未保存的更改" : model.message)
                        .font(.callout).foregroundStyle(.secondary).lineLimit(2)
                    Spacer()
                    Button("还原") { model.revert() }.disabled(!model.changed)
                    Button("保存并应用") { model.save() }.keyboardShortcut(.defaultAction)
                        .disabled(!model.changed)
                }.padding(.horizontal, 20).frame(height: 58)
            }
        }
        .toggleStyle(.switch)
        .tint(.indigo)
        .frame(width: 730, height: 548)
        .onChange(of: model.draft) { _ in if model.changed { model.message = "" } }
    }

    @ViewBuilder private var voice: some View {
        Section {
            Toggle(isOn: $model.draft.middle) {
                Text("接管滚轮中键")
                Text("请先停用其他工具的中键绑定，避免重复触发。")
            }
            Picker("触发方式", selection: $model.draft.mode) {
                Text("双模式").tag(VoiceMode.both)
                Text("单击切换").tag(VoiceMode.toggle)
                Text("按住说话").tag(VoiceMode.hold)
            }.pickerStyle(.segmented)
        }
        Section {
            if model.draft.mode != .hold {
                TextField("单击开始，再点结束", text: $model.draft.click)
                    .textFieldStyle(.roundedBorder).monospaced()
            }
            if model.draft.mode != .toggle {
                TextField("按住说话，松开结束", text: $model.draft.hold)
                    .textFieldStyle(.roundedBorder).monospaced()
            }
            if model.draft.mode == .both {
                HStack {
                    Text("长按阈值")
                    Slider(value: Binding(get: { Double(model.draft.threshold) },
                                          set: { model.draft.threshold = Int($0.rounded()) }),
                           in: 100...1500, step: 25).accessibilityLabel("长按阈值")
                    Text("\(model.draft.threshold) ms").monospacedDigit().frame(width: 66)
                    Stepper("微调", value: $model.draft.threshold, in: 100...1500, step: 25).labelsHidden()
                }
            }
        } header: { Text("语音快捷键") } footer: {
            switch model.draft.mode {
            case .both: Text("短按松手切换语音，按住达到阈值后进入按住说话。")
            case .toggle: Text("松开时切换语音，按多久都不会进入按住说话。")
            case .hold: Text("按下立即开始，松开结束，无需等待长按阈值。")
            }
        }
        Section("微信输入法 · 只读识别") {
            HStack {
                if let found = model.detected {
                    VStack(alignment: .leading) {
                        Text("单击 \(found.click)　长按 \(found.hold)")
                        if !found.enabled { Text("请核对两项语音开关和全局生效设置。").foregroundStyle(.orange) }
                    }
                    Spacer()
                    Button("采用") {
                        if model.draft.mode != .hold { model.draft.click = found.click }
                        if model.draft.mode != .toggle { model.draft.hold = found.hold }
                    }
                } else {
                    Text("未识别，请手动填写。").foregroundStyle(.secondary)
                    Spacer()
                }
                Button("刷新") { model.detect() }
            }
        }
    }

    @ViewBuilder private var sounds: some View {
        Section {
            Toggle(isOn: $model.draft.autoMute) {
                Text("录音时自动静音")
                if !model.supportsMute {
                    Text("当前系统不支持按进程检测麦克风活动。")
                } else if model.muteStatus == .failed {
                    Text(model.muteStatus.label).foregroundStyle(.orange)
                } else if model.draft.autoMute && model.muteStatus != .off {
                    Text(model.paused ? "已暂停" : model.muteStatus.label)
                } else {
                    Text("微信输入法使用麦克风时静音默认输出，结束后恢复。")
                }
            }.disabled(!model.supportsMute && !model.draft.autoMute)
        }
        Section("中键提示音") {
            ForEach(SoundStyle.allCases, id: \.self) { style in
                Button {
                    model.draft.style = style
                } label: {
                    HStack(spacing: 12) {
                        Image(systemName: style.details.icon).foregroundStyle(.indigo)
                            .frame(width: 24, height: 24).background(.indigo.opacity(0.1), in: RoundedRectangle(cornerRadius: 6))
                        Text(style.details.name).fontWeight(.medium)
                        Text(style.details.hint).foregroundStyle(.secondary)
                        Spacer()
                        Image(systemName: model.draft.style == style ? "checkmark.circle.fill" : "circle")
                            .foregroundStyle(model.draft.style == style ? Color.indigo : .secondary)
                    }.contentShape(Rectangle())
                }.buttonStyle(.plain).accessibilityAddTraits(model.draft.style == style ? .isSelected : [])
            }
        }
        Section {
            HStack {
                Label("提示音量", systemImage: model.draft.soundLevel == 0 ? "speaker.slash" : "speaker.wave.2")
                Slider(value: $model.draft.soundLevel, in: 0...1, step: 0.05).accessibilityLabel("提示音音量")
                Text(model.draft.soundLevel.formatted(.percent.precision(.fractionLength(0))))
                    .monospacedDigit().frame(width: 46)
            }
            HStack(spacing: 20) {
                cueRow("开始音", .start, $model.draft.playStart)
                Divider()
                cueRow("结束音", .end, $model.draft.playEnd)
            }
        } footer: {
            if model.draft.autoMute && Cue.start.enabled(in: model.draft) {
                Text("试听不会录音。关闭开始音可让中键更快静音，结束音不受影响。")
            } else {
                Text("试听不会录音。提示音仅代表中键指令，录音状态以输入法为准。")
            }
        }
    }

    private func cueRow(_ title: String, _ cue: Cue, _ enabled: Binding<Bool>) -> some View {
        HStack {
            Text(title)
            Spacer()
            Button { model.preview(cue) } label: { Label("试听", systemImage: "play.fill") }
                .disabled(model.draft.soundLevel == 0).accessibilityLabel("试听\(title)")
            Toggle(title, isOn: enabled).labelsHidden()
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
                VStack(spacing: 8) {
                    HStack {
                        TextField("应用标识", text: $rule.app, prompt: Text("例如 com.apple.Safari"))
                            .labelsHidden().textFieldStyle(.roundedBorder)
                        Button(role: .destructive) {
                            model.draft.rules.removeAll { $0.id == rule.id }
                        } label: { Image(systemName: "minus.circle") }.buttonStyle(.plain).help("删除此规则")
                    }
                    RuleEditor(rule: $rule)
                }
            }
            Button("添加应用规则") { model.draft.rules.append(Rule()) }
        }
    }

    @ViewBuilder private var general: some View {
        Section {
            Toggle("隐藏菜单栏图标", isOn: $model.draft.menuHidden)
            Toggle("隐藏 Dock 图标", isOn: $model.draft.hidden)
            Toggle("登录时启动（立即生效）", isOn: Binding(get: { model.login }, set: model.setLogin))
        } header: { Text("后台运行") } footer: {
            if model.draft.menuHidden {
                Text("隐藏后，在「应用程序」中重新打开 MouseChord，或用 Spotlight 搜索它，即可返回设置。")
            }
        }
        Section {
            LabeledContent("辅助功能", value: model.trusted ? "已授权" : "鼠标接管需要授权")
            HStack {
                Button("打开辅助功能设置", action: model.openAccessibility)
                Button("重新检测") { model.restart() }
            }
        } header: { Text("系统权限") } footer: {
            if !model.trusted {
                Text("在列表中打开 MouseChord。若已打开，请先关闭再打开。授权后自动恢复已启用的接管，无需重启。")
            }
        }
        Section("配置文件 · 不含登录项和权限") {
            HStack {
                Button("导入…") { model.transfer(importing: true) }
                Button("导出…") { model.transfer(importing: false) }
            }
        }
    }
}

extension MuteStatus {
    var label: String {
        switch self {
        case .off: return "保存后生效，支持中键和键盘"
        case .unavailable: return "等待微信输入法音频进程"
        case .idle: return "等待录音 · 支持中键和键盘"
        case .starting: return "已检测到录音，正在确认输出状态"
        case .muted: return "录音中 · 系统输出已静音"
        case .alreadyMuted: return "录音前已静音，将保持原样"
        case .overridden: return "已手动取消静音，本次不再接管"
        case .unsupported: return "当前输出设备暂时无法自动静音"
        case .timedOut: return "录音超过 5 分钟，已停止接管"
        case .restoring: return "正在恢复系统声音"
        case .failed: return "输出设备未能恢复，请检查系统静音"
        }
    }
}

private extension SoundStyle {
    var details: (name: String, hint: String, icon: String) {
        switch self {
        case .classic: return ("经典", "清晰的上扬与下降双音", "waveform")
        case .wood: return ("木鱼", "短促、温暖的轻敲声", "circle.grid.cross")
        case .chime: return ("风铃", "清亮双音，带一点余韵", "bell")
        case .drop: return ("水滴", "圆润轻巧的滑音", "drop")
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
