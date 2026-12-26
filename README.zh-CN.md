# Remote Commander Tray

<img src="packaging/Assets/ListingLogo.png" alt="Remote Commander Tray 应用图标" width="80" height="80">

让 [Desktop Commander Remote](https://github.com/wonderwhy-er/DesktopCommanderMCP) 在后台运行，不用一直开着终端窗口。Windows 版是个轻量的托盘工具，能查看连接状态、重启或停止客户端。Linux Beta 提供独立的服务控制窗口。

**[Windows：从 Microsoft Store 安装](https://apps.microsoft.com/detail/9PK9DMKPH68Q)** · [Windows 便携版](https://github.com/PeterShanxin/Remote-Commander-Tray/releases/latest) · [Linux Beta](https://github.com/PeterShanxin/Remote-Commander-Tray/releases/download/v0.3.0/RemoteCommanderTray-linux-beta.tar.gz) · [Windows 迁移指南](docs/STORE.md) · [隐私政策](docs/PRIVACY.md)

它不重新实现 Desktop Commander，也不读取其凭据文件。它只管理一个 `desktop-commander remote` 进程。
Windows 的普通日志和诊断报告不保留 CLI 原始输出；Linux 不保存客户端输出。

[English](README.md)

<img src="docs/assets/hero.zh-CN.gif" width="1040" alt="动图：Windows 通知区域里的 Remote Commander Tray 图标。悬停提示显示连接状态从已连接变为离线、正在重连，再回到已连接。需要登录时弹出通知，点击后打开浏览器；托盘菜单里有重新连接、重新认证、停止 Agent 和查看日志。">

[观看发布短片](https://github.com/user-attachments/assets/a829301f-5549-4a1a-a61a-19d91324b6d6) · [下载原版中文短片](https://github.com/PeterShanxin/product-films/releases/download/rct-launch-v1.1.0/remote-commander-tray-launch-zh-v5.mp4)

## Linux Beta

[下载 v0.3.0 Linux 安装包](https://github.com/PeterShanxin/Remote-Commander-Tray/releases/download/v0.3.0/RemoteCommanderTray-linux-beta.tar.gz)。已在 Ubuntu 24.04 x64 的 systemd 用户会话测试，桌面窗口使用 Tk。它没有系统托盘图标，只显示服务是否运行，不显示远程连接是否在线。

先装好 Node.js 22.12 或更新版本和官方 CLI，在 CLI 配对后停止终端进程。解压后用普通用户运行 `./remote-commander-tray install`，再从应用菜单打开 **Remote Commander Tray (Linux Beta)**，点 **Start**。无桌面用法、卸载和完整环境要求见 [Linux Beta 指南](docs/LINUX_BETA.md)。自动化测试使用模拟客户端，未覆盖真实账号配对。

## Windows 功能

- 登录 Windows 后自动启动 Remote Device，不弹出 console 窗口。
- 托盘图标显示 CLI 最近报告的连接状态。
- Agent crash 后自动重启，退避间隔 `5s → 15s → 30s → 60s`。
- 网络短暂抖动时不重启 agent：官方 device 自己处理 heartbeat、stale connection
  和 channel recreation。
- 登录失效时明确提醒，一次点击即可重新认证。
- 同时管理一个 agent 进程组，替换前先回收整组进程。已有的计划任务或手动 CLI 必须先停用。

## Windows 环境要求

| 项目 | 要求 |
| --- | --- |
| 系统 | 商店版需 Windows 10 2004 或以上，便携版需 1809 或以上。支持 x64 和 ARM64 |
| 运行时 | 无需安装 - 发布的 `.exe` 是 self-contained |
| Agent | Node.js + `@wonderwhy-er/desktop-commander` |
| 权限 | 普通用户即可，不需要管理员，不使用 Scheduled Task |

先安装官方 CLI：

```powershell
npm install -g @wonderwhy-er/desktop-commander
```

商店版需要 Node.js 22.12 或以上版本、已安装的官方 CLI 和 Desktop Commander Remote 账户。仅便携版在找不到 CLI 时会回退到 `npx`，首次运行时自动下载。

## 安装 Windows 便携版

1. 从 [releases 页面](https://github.com/PeterShanxin/Remote-Commander-Tray/releases)
   下载 `RemoteCommanderTray-win-x64.exe` 或 `RemoteCommanderTray-win-arm64.exe`。
2. 放到任意目录，推荐 `%LOCALAPPDATA%\Programs\RemoteCommanderTray\`。
3. 运行后出现在通知区域，并自动启动 agent。
4. 右键菜单勾选 **Launch at sign-in**。

便携版没有安装程序，也不会自动更新。升级时直接替换 `.exe`。

### 如果你已经用别的方式在跑 Remote Device

托盘的单实例保护只管其他托盘进程，它不知道你已有的 scheduled task、快捷方式或终端窗口。
启用托盘前请先停用那个启动方式，否则会有两个 supervisor 管同一个设备。托盘不会去杀
其他 Node 进程。

如果 **Launch at sign-in** 显示 "(turned off in Windows)"，说明你在 Windows 的"启动应用"
页面里关掉了它。请在 Windows 中重新启用，点击该菜单项会提示打开该页面。
无法读取或识别系统的启动许可记录时会显示未知，不会误报已启用。

## Windows 托盘状态

图标不只靠颜色区分，每个状态有各自的图形：

| 图形 | 状态 | 含义 |
| --- | --- | --- |
| 对勾 | Online（已连接） | CLI 最近一次报告设备在线 |
| 问号 | Status unconfirmed（状态待确认） | 电脑刚从睡眠或休眠中唤醒，托盘正在等待 CLI 检查连接 |
| 三点 | Connecting / Reconnecting | 正在启动，或正在重建断开的 channel |
| 三点 | Stopping | 正在清理当前进程组 |
| 钥匙 | Authentication required | 登录尚未完成，或会话已失效需要重新认证 |
| 叉 | Offline / Error | Agent 启动失败、退出，或长时间卡住 |
| 暂停 | Stopped | 你手动停止了 agent |

Tooltip 形如：`Remote Commander - Online - YOURMACHINE`。

唤醒后，CLI 一旦报告连接、登录或出错，图标就会随之更新。如果同一进程一直运行，而且没有新的状态报告，托盘会在宽限期结束后的首次检查时恢复显示“已连接”。宽限期默认 3 分钟，可在 `settings.json` 中用 `wakeGraceSeconds` 调整，最短 90 秒。“上次连接”仍显示 CLI 上次报告在线的时间。这次显示更新不会重启进程或弹出通知。单独解锁屏幕不会开始宽限期。

## 右键菜单

```
✓ Online - YOURMACHINE
Last connected: 13:52

  （登录区块，仅在需要认证时出现）
  Open sign-in page
  Copy code: WDJB-MJHT

Restart connection
Re-authenticate...
Stop agent            （停止后变成 "Start agent"）

Open Remote MCP
Open logs
Copy diagnostics

✓ Launch at sign-in
About
Exit
```

左键单击图标会用气泡显示当前状态。

## 通知

只在真正需要你处理时打扰你：

- 需要登录；
- Agent 连续多次启动失败；
- Agent 在运行但长时间连不上；
- 你手动执行了 re-authentication，需要去浏览器完成。

普通的自动重连不弹通知。

## 重新认证

**Re-authenticate...** 只做四件事：

1. 停止并回收当前整组进程；
2. 调用官方 `desktop-commander remote --logout`；
3. 重新启动 `desktop-commander remote`；
4. 显示官方 CLI 打印出来的登录地址和验证码。

托盘从不读取、写入、复制或解析 `device.json`，也不实现 OAuth 流程的任何部分。
从 CLI 0.3.2 起，注销还会在服务器上撤销这台设备，服务器确认前保留本地凭据。
注销失败或超时会明确报错并保持停止，不会假装登录成功；可以重试，或选择**重新连接**保留当前登录。
如果登录本来就已失效，即使注销失败，托盘也会启动官方 CLI 让你重新登录；旧设备请在 Desktop Commander 网页后台移除。终止性会话失效、登录被拒绝或超时
只提醒一次并等待用户操作，不会自动反复弹浏览器，也不会自动删除凭据。

## 文件

所有本地文件都在 `%LOCALAPPDATA%\RemoteCommanderTray\`：

```
settings.json
logs\agent.log            （1 MB 自动 rotation，保留 3 份）
logs\agent-verbose.log    （仅在 verboseAgentLog 打开时）
```

`agent.log` 仅保存托盘生命周期和固定的状态分类，不保存 CLI 原始状态后缀、未知文本、
验证码/登录地址、工具参数或返回内容。未知输出仅记录省略标记和长度。
正则脱敏只是额外防护，不作为任意文本绝不含敏感数据的保证。

`Copy diagnostics` 仅复制结构化状态、时间、重启次数和启动状态，不复制任何日志尾部
（包括旧版本写过的日志）、账户/设备标识、命令参数、原始错误或验证码。

`verboseAgentLog` 是显式开启的独立调试日志，可能包含工具读取的私人内容。
普通诊断不会读取它；分享前必须自行检查。

`settings.json` 的各项含义见 [英文 README](README.md#settingsjson)。

"Launch at sign-in" 不在 settings.json 中保存副本。托盘同时读取用户的 Run 注册项
和 Windows 的 StartupApproved 状态，但绝不改写 StartupApproved。
移动程序时更新启动路径也会保留系统禁用选择；显示的是观察到的状态，不保证系统策略
一定允许下次登录启动。

## 安全边界

托盘：

- 不读取或管理 OAuth 凭据；
- 不读写 `device.json`；
- 不实现 OAuth；
- 不实现 Remote MCP protocol；
- 不执行来自网络的 commands。

官方 Desktop Commander 继续拥有 authentication、device identity、Remote MCP 连接、
MCP 命令执行和全部凭据。托盘只读取 CLI 自己的 stdout / stderr 来判断该画什么。

状态解析基于已验证的 CLI 版本，是尽力观察，不是独立的服务器在线探测。
支持旧版的无时间前缀输出，也识别 CLI 0.3.1 的 `[HH:mm:ss] ` 前缀。仅移除这种精确的时间前缀，
随后仍通过 JSON 和工具结果过滤，返回内容不会参与状态匹配。托盘不为官方 CLI 执行的命令提供安全沙箱。

每组进程在创建时就原子地加入独立的 Windows Job Object。创建或清理失败时停止恢复，
不退回无约束进程。正常子进程均在回收范围内；通过其他 Windows 服务刻意启动的进程
不属于此保证。

## 从源码构建

```powershell
dotnet test RemoteCommanderTray.sln
dotnet publish src/RemoteCommanderTray/RemoteCommanderTray.csproj -c Release -r win-x64   -o publish/win-x64
dotnet publish src/RemoteCommanderTray/RemoteCommanderTray.csproj -c Release -r win-arm64 -o publish/win-arm64
```

每次 publish 产出单个 self-contained 的 `RemoteCommanderTray.exe`（约 50 MB）。
不开启 trimming：WinForms 不是 trim-safe 的。

Windows x64 和 ARM64 跑 Windows CI。Ubuntu CI 单独跑 .NET Core 测试，也验证 Linux Beta 的安装包和服务。Linux/macOS 可以运行核心测试：

```sh
dotnet test tests/RemoteCommanderTray.Core.Tests/RemoteCommanderTray.Core.Tests.csproj -c Release
```
自动化覆盖、真实环境测试范围和仍需人工验收的项目见 [验证说明](docs/verification.md)。

## Windows 界面语言

Windows 托盘支持英文与简体中文。右键托盘图标，选择 **语言 / Language**，即可选用**跟随系统**、**English** 或 **简体中文**。托盘只更新 `settings.json` 中的 `language` 字段（`auto`、`en` 或 `zh-CN`），保留你对其他设置的修改。保存后语言立即生效，无须重启远程 Agent。

## 参与贡献

请参阅[贡献指南](CONTRIBUTING.md)、[编码规范](docs/CODING_STANDARDS.md)和[写作指南](docs/WRITING_GUIDE.md)。

## 不包含的功能

完整 Desktop Commander GUI、文件管理、terminal、MCP configuration editor、聊天 UI、
account management、auto-updater、多设备 dashboard。暂无 macOS 应用。

## 许可

MIT，见 [LICENSE](LICENSE)。
