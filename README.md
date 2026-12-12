# MouseChord

轻量的 macOS 菜单栏工具。用鼠标中键控制输入法语音，用侧键后退和前进。两项功能独立开关，默认都关闭。MouseChord 只模拟输入事件，不采集音频，也不会自动按回车发送消息。

## 构建与启动

需要 macOS 13 或更高版本，并安装含 Swift 的 Xcode 命令行工具。在仓库根目录运行以下命令。

```sh
make test
make build
open build/MouseChord.app
```

建议先把应用复制到「应用程序」文件夹，再从固定位置启动。点击菜单栏鼠标图标，打开「设置 → 通用与权限」，在系统辅助功能中授权并返回重新检测。本地构建使用临时签名，重新构建后可能需要重新授权。先保留原有工具的配置和登录启动设置，验证通过后再决定是否让 MouseChord 登录时启动。

## 分阶段切换

### 1. 先验证中键语音

在微信输入法中确认语音快捷键已全局生效。先用实体键盘在空白文稿里分别试用两种模式，再把对应快捷键填入 MouseChord。

| 中键操作 | 输入法功能 | 快捷键示例 | 预期效果 |
| --- | --- | --- | --- |
| 单击 | 启动语音输入 | `fn+space` | 单击开始，再单击结束 |
| 长按超过设定阈值 | 按住说话 | `rcmd`（右 ⌘） | 按住说话，松开后文字写入文稿 |

快捷键用 `+` 连接，例如 `cmd+option+shift+v`。先确认输入法能绑定该组合。即使实体键有效，输入法也可能忽略模拟按键，尤其是 `fn` 或单独的修饰键。

支持 `cmd`、`option`、`shift`、`ctrl`（加前缀 `r` 表示右侧）和 `fn`，可搭配英文字母、数字、`[`、`]`、`space`、`left`、`right`、`up`、`down` 或 `F13`–`F19`。按美式键盘物理位置发送。单独使用普通字符或回车会被拒绝。避免与系统和应用快捷键重复。

默认阈值 250 毫秒。短按松手发送一次，是否开始或结束由输入法决定，MouseChord 不读取录音状态。长按期间侧键映射暂不执行。暂停、正常退出、休眠或监听超时会释放模拟按键。系统连续报告松手 50 毫秒或持续按住达 5 分钟时也会兜底清理。强制杀进程无法保证清理。

暂时停用闪电说等工具的中键绑定，只开启 MouseChord 的中键功能。分别测试单击和长按，再确认松开后可正常打字。若误触长按，调高阈值。若语音无法结束，先用输入法自身的结束操作停止语音，再关闭中键功能并恢复原绑定。

### 2. 再验证侧键导航

暂时停用 LinearMouse 等工具中重叠的侧键规则，再开启侧键功能。MouseChord 按**前台应用**匹配规则，测试前先激活目标窗口。

- **通用导航**沿用 [LinearMouse 0.13.0 的应用范围](https://github.com/linearmouse/linearmouse/blob/v0.13.0/LinearMouse/EventTransformer/UniversalBackForwardTransformer.swift)，对 Apple 应用、ForkLift、Firefox 和 Opera 模拟导航手势，其余应用原样放行。
- **快捷键**可为侧键 3、4 分别指定后退、前进操作。Edge、Android Studio、Notion、Slack 预设 `⌘[` 和 `⌘]`，Obsidian 预设 `⌘⌥←` 和 `⌘⌥→`。
- **原样放行**把侧键交给应用自行处理，适合远程桌面。

在有浏览历史的窗口中各按一次后退、前进，确认每次只移动一页。再切换到远程桌面，检查侧键能否传给远端。

自动模式参考 [LinearMouse 的导航手势实现](https://github.com/linearmouse/linearmouse/blob/v0.13.0/Modules/GestureKit/Sources/GestureKit/GestureEvent%2BNavigationSwipe.swift)，依赖 macOS 非公开事件字段。系统更新后手势可能失效，且应用对手势和键盘快捷键的支持可能不同。遇到问题可单独改用快捷键或原样放行。

## 暂停与回退

排查冲突时，从菜单栏暂停 MouseChord。要恢复原有方案，先关闭对应功能或退出 MouseChord，再恢复原工具的绑定。若已开启 MouseChord 登录启动，回退时一并关闭。更换配置前可先导出备份，之后从设置导入恢复。

## 配置与扩展

设置保存在 `~/Library/Application Support/MouseChord/config.json`。导出包含当前编辑的快捷键、应用标识、开关与阈值，请只导入可信文件，核对后点「保存并应用」。暂停只对本次运行有效，登录项由系统单独管理。匹配依据是前台应用，未区分鼠标设备，后台窗口和驱动重映射可能导致行为差异。

`Sources/Core.swift` 中的 `Router` 负责按钮时序，`Rule` 选择应用规则，`Action` 定义动作。新增动作时在 `Sources/Events.swift` 的 `Emitter` 中实现，并用 `Tests/Checks.swift` 的内存事件接收器验证。测试不会向系统发键。

## 许可

[MIT](LICENSE)
