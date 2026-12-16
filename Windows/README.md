# MouseChord for Windows

轻量的 Windows 原生托盘工具（.NET 10 / WPF + Win32 Hook + WASAPI），把 Mac 端 `MouseChord` + 官方微信输入法的语音体验带到 Windows，并支持在使用 **网易 UU 远程** 控制 Mac 时，将本机微信输入法转写与智能整理后的文字自动透传到远程 macOS。

## 核心能力

- **双触发器统一操控微信输入法**：
  - **右 Alt（`RAlt`）**：单击启动自由语音输入（再按右 Alt、鼠标中键或任意非修饰键结束，绝不自动回车发消息；按 `Esc` 取消），长按超过阈值（默认 `250ms`）进入按住说话，松手立即结束。
  - **鼠标中键（`MButton`）**：与 Mac 端 MouseChord 保持一致的双模式（单击自由语音 + 长按按住说话）。
  - 自动只读识别本机微信输入法 `WeTypeSharedData.pb` 中配置的快捷键（默认 `ctrl+win+shift` 与 `ctrl+win`）。
- **四套本地合成提示音 + 录音自动静音**：
  - 内置经典（闪电说风格）、木鱼、风铃、水滴四套 48kHz 本地合成提示音，可独立开关开始/结束音与音量。
  - 通过 WASAPI 实时监测 `wetype_update.exe` 麦克风采集会话，开始录音时自动静音系统扬声器、结束后恢复；保留原有静音状态、录音期间手动取消静音、输出设备切换与超时保护。
- **UU 远程（GameViewer）macOS 语音透传与剪贴板兼容**：
  - 通过 `uuyc-cli.exe device list --json` 自动识别所有唯一名称的 macOS 远程设备窗口。
  - 在 UU 远程 Mac 窗口中触发语音时，自动在微信输入法绿色麦克风浮窗上方留出充足间距弹出极简浅色半透明流光卡片（无冗余标题与设备名、带流转极光边框与呼吸声波、随文字自动向上扩展；亦可在设置中切换为完全隐身或深色流光卡片），接收本机微信输入法的原生 TSF 转写与 AI 整理文本；结束后自动写入剪贴板、切回 UU 窗口并发送 `Alt+V`（远程 Mac 映射为 `Command+V`）上屏，绝不自动按回车。
  - 在 UU 远程 Mac 窗口内同样支持手动 `Ctrl+V` 自动转为 `Command+V`。
- **静默后台运行**：
  - 支持通过当前用户交互式计划任务开机自动启动（无 UAC 弹窗）。
  - 支持隐藏右下角系统托盘图标；隐藏后再次运行 `MouseChord.exe` 即可唤出设置窗口。

## 构建与测试

需要 Windows 10/11 与 `.NET 10 SDK`（含 Windows Desktop Runtime）：

```powershell
dotnet build Windows\MouseChord.sln -c Release
dotnet run --project Windows\MouseChord.Win.Tests\MouseChord.Win.Tests.csproj -c Release
dotnet publish Windows\MouseChord.Win\MouseChord.Win.csproj -c Release -o dist\MouseChord
```

## 前置检查（微信输入法设置）

在 Windows 微信输入法「设置 → 语音输入」中确认：

1. 已勾选 **启动语音输入**（默认 `Ctrl + Win + Shift`）
2. 已勾选 **按住说话**（默认 `Ctrl + Win`）
3. 已开启 **快捷键全局生效**

在 UU 远程中控制 Mac 时，建议确认键盘映射保持 `Alt → Command`、`Win → Option`、`Ctrl → Control`。

## 配置与日志

- 配置文件：`%APPDATA%\MouseChord\config.json`
- 诊断日志（不记录语音文本内容）：`%LOCALAPPDATA%\MouseChord\mousechord.log`
- 计划任务名称：`MouseChord`
