# Remote Commander Tray

<img src="packaging/Assets/ListingLogo.png" alt="Remote Commander Tray app icon" width="80" height="80">

Keep [Desktop Commander Remote](https://github.com/wonderwhy-er/DesktopCommanderMCP) running without leaving a terminal window open. On Windows, a lightweight system tray app shows your connection status and lets you restart or stop the agent. Linux Beta provides a separate service control window.

**[Windows: Install from Microsoft Store](https://apps.microsoft.com/detail/9PK9DMKPH68Q)** · [Windows portable](https://github.com/PeterShanxin/Remote-Commander-Tray/releases/latest) · [Linux Beta](https://github.com/PeterShanxin/Remote-Commander-Tray/releases/download/v0.3.0/RemoteCommanderTray-linux-beta.tar.gz) · [Windows migration guide](docs/STORE.md) · [Privacy policy](docs/PRIVACY.md)

It does not reimplement Desktop Commander or read its credential store. It manages one `desktop-commander remote` process. Windows omits raw CLI output
from ordinary logs and copied diagnostics; Linux does not retain agent output.

[中文说明](README.zh-CN.md)

<img src="docs/assets/hero.gif" width="1040" alt="Animation: the Remote Commander Tray icon in the Windows notification area. The tooltip shows the connection status as it changes from Online to Offline, Reconnecting and Online again. A sign-in notification opens the browser, and the tray menu shows Restart connection, Re-authenticate, Stop agent and Open logs.">

[Watch the launch film](https://github.com/user-attachments/assets/29d50e07-b58c-49ce-9773-f3f5914098f7) · [Download the original English film](https://github.com/PeterShanxin/product-films/releases/download/rct-launch-v1.1.0/remote-commander-tray-launch-en-v5.mp4)

## Linux Beta

[Download the v0.3.0 Linux archive](https://github.com/PeterShanxin/Remote-Commander-Tray/releases/download/v0.3.0/RemoteCommanderTray-linux-beta.tar.gz). The beta was tested on Ubuntu 24.04 x64 with a systemd user session and a Tk desktop window. It is not a tray icon, and it shows whether the service is running, not whether the device is connected.

Install Node.js 22.12+ and the official CLI, pair in the official CLI, and stop that terminal agent. Extract the archive and run `./remote-commander-tray install` as your usual user. Open **Remote Commander Tray (Linux Beta)** from the application menu and select **Start**. For headless use, uninstall, and prerequisites, see the [Linux Beta guide](docs/LINUX_BETA.md). Automated tests use a synthetic agent; real pairing was not tested.

## Windows features

- Starts the Remote Device when you sign in to Windows, with no console window.
- Shows the latest CLI-reported connection status in the notification area, at a glance.
- Restarts the agent automatically if it crashes, with a `5s → 15s → 30s → 60s` backoff.
- Leaves the agent alone during ordinary network blips, because the official device
  already handles heartbeats, stale connections and channel recreation itself.
- Tells you clearly when sign-in has expired, and re-authenticates in one click.
- Owns one agent generation at a time and drains its process group before replacement.
  Existing scheduled tasks or manually started devices must be stopped separately.

## Windows requirements

| Item | Requirement |
| --- | --- |
| OS | Windows 10 2004 or later for Store, 1809 or later for portable. Both support x64 and ARM64. |
| Runtime | None - the published `.exe` is self-contained |
| Agent | Node.js plus `@wonderwhy-er/desktop-commander` (see below) |
| Privileges | Ordinary user; no admin rights, no scheduled task |

Install the agent once:

```powershell
npm install -g @wonderwhy-er/desktop-commander
```

The Store edition requires Node.js 22.12 or later, the installed CLI, and a Desktop Commander Remote account. Only the portable edition can download a missing CLI through `npx`.

## Install the Windows portable edition

1. Download `RemoteCommanderTray-win-x64.exe` or `RemoteCommanderTray-win-arm64.exe`
   from the [releases page](https://github.com/PeterShanxin/Remote-Commander-Tray/releases).
2. Put it anywhere you like - `%LOCALAPPDATA%\Programs\RemoteCommanderTray\` is a good spot.
3. Run it. It appears in the notification area and starts the agent.
4. Right-click the icon and tick **Launch at sign-in**.

The portable edition has no installer or auto-updater. To update it, replace the `.exe`.

### If you already run the Remote Device another way

The tray's single-instance guard only coordinates other copies of the tray. It does not
know about a scheduled task, a shortcut, or a terminal window you already use to run
`desktop-commander remote`. Stop and disable that launcher before enabling the tray,
otherwise two supervisors will run the same device. The tray will not go looking for
other Node processes to kill.

If **Launch at sign-in** shows "(turned off in Windows)", Windows has disabled the entry
from its own Startup Apps page. Use that Windows page to re-enable it; clicking the item offers to open the page.
An unreadable or unfamiliar approval record is shown as unknown, never falsely enabled.

## Windows tray states

Each state has its own shape as well as its own colour, so it stays readable without
relying on colour alone.

| Icon | State | Meaning |
| --- | --- | --- |
| Check | Online | The CLI last reported that the device was online |
| ? | Status unconfirmed | The computer woke from sleep or hibernation. The tray is allowing time for the CLI to detect a lost connection. |
| Dots | Connecting / Reconnecting | Starting up, or re-establishing a dropped channel |
| Dots | Stopping | The tray is cleaning up the current process group |
| Key | Authentication required | Sign-in is pending or the session needs re-authentication |
| Cross | Offline / Error | The agent failed, exited, or has been stuck for too long |
| Pause | Stopped | You stopped the agent |

Tooltip: `Remote Commander - Online - YOURMACHINE`.

After wake, a connection, sign-in or error report updates the icon immediately.
If the same agent keeps running without a new status report, the tray shows **Online**
again on its first health check after the grace period (three minutes by default).
The last connected time still shows when the CLI last reported the device online.
The agent keeps running and the tray shows no notification. Unlocking the screen
alone does not start a grace period.

## Menu

```
✓ Online - YOURMACHINE
Last connected: 13:52

  (sign-in section, only while authentication is required)
  Open sign-in page
  Copy code: WDJB-MJHT

Restart connection
Re-authenticate...
Stop agent            (becomes "Start agent" when stopped)

Open Remote MCP
Open logs
Copy diagnostics

✓ Launch at sign-in
About
Exit
```

Left-clicking the icon shows the current status as a balloon.

## Notifications

You are only interrupted when you actually have to do something:

- sign-in is required;
- the agent has failed to stay running several times in a row;
- the agent has been running but not connected for several minutes;
- you asked to re-authenticate and the browser flow is now waiting for you.

Ordinary reconnects are silent.

## Re-authenticate

**Re-authenticate...** does exactly four things:

1. stops the entire owned process generation;
2. runs the official `desktop-commander remote --logout`;
3. starts `desktop-commander remote` again;
4. shows the sign-in page and code that the official CLI prints.

The tray never reads, writes, copies or parses `device.json`, and never implements any
part of the OAuth flow. Since CLI 0.3.2, logout also revokes the device on the server
and keeps the saved credentials until the server confirms. A failed or timed-out logout
leaves the agent stopped and reports failure instead of pretending to sign in
successfully. Retry it, or select **Restart connection** to keep the current sign-in.
If the sign-in was already lost, the tray starts the agent for a new sign-in even when
logout fails; remove the old device in the Desktop Commander dashboard. Terminal session
loss and denied or expired sign-in prompts pause for user action with one notification: the tray does
not repeatedly open browsers or delete credentials automatically.

## Files

Everything the tray writes lives in `%LOCALAPPDATA%\RemoteCommanderTray\`:

```
settings.json
logs\agent.log            (rotated at 1 MB, 3 files kept)
logs\agent-verbose.log    (only when verboseAgentLog is on)
```

`agent.log` contains tray lifecycle events and canonical status categories only.
It never stores raw CLI status suffixes, unknown text, verification codes/URLs, or tool
arguments/results. Tool activity and omitted output use fixed descriptions or lengths.
Regex redaction is additional protection, not a guarantee over arbitrary data.

Setting `verboseAgentLog` explicitly opts into a separate sensitive debug file. It can
contain private tool output even after best-effort redaction. Do not share it without
review. Neither current nor historical logs are included by **Copy diagnostics**.

### settings.json

| Key | Default | Meaning |
| --- | --- | --- |
| `startAgentOnLaunch` | `true` | Start the agent when the tray starts |
| `agentExecutable` | `null` | Override the auto-detected CLI path |
| `agentArguments` | `null` | Arguments inserted before `remote` |
| `remoteMcpUrl` | `https://mcp.desktopcommander.app` | Opened by "Open Remote MCP" |
| `stalledConnectionMinutes` | `5` | How long a stuck reconnect runs, not counting sleep, before you are told |
| `startFailureAlertThreshold` | `3` | Consecutive failed starts before you are told |
| `healthyRunSeconds` | `60` | A run this long resets the restart backoff |
| `wakeGraceSeconds` | `180` | Seconds to wait after wake before showing Online again if the CLI stays quiet (minimum 90) |
| `logMaxBytes` | `1048576` | Rotate `agent.log` past this size |
| `logRetainedFiles` | `3` | How many rotated logs to keep |
| `notificationsEnabled` | `true` | Desktop notifications on or off |
| `verboseAgentLog` | `false` | Also write raw agent output to `logs/agent-verbose.log` |

"Launch at sign-in" is deliberately not copied into settings.json. The tray reads the
current user's `Run` registration together with Windows' `StartupApproved` decision.
It never writes `StartupApproved`; a system disable is preserved when moving/updating
the executable. This is an observed registration state, not a promise about OS policy
or the next sign-in.

### Copy diagnostics

Produces something like:

```
Tray:           0.2.0
OS:             Microsoft Windows NT 10.0.26100.0 (Arm64)
State:          Online
Agent:          running
Last connected: 2026-01-01 13:52:04
Restart count:  0 (total 0)
...
```

The report contains structural state, timestamps, restart counts and startup status.
It excludes log tails (including logs written by older versions), account/device IDs,
command arguments, raw error strings, verification URLs and codes. Use **Open logs**
locally for operational detail; verbose output is a separate explicit opt-in.

## Security boundaries

The tray:

- does not read or manage OAuth credentials;
- does not read or write `device.json`;
- does not implement OAuth;
- does not implement the Remote MCP protocol;
- does not execute commands received from the network.

The official Desktop Commander keeps authentication, device identity, the Remote MCP
connection, MCP command execution and all credentials. The tray only reads the CLI's
own stdout and stderr to work out what to draw.

CLI status parsing is version-specific, best-effort observation rather than an
independent server health check. Both older plain status lines and the `[HH:mm:ss] `
prefix observed in CLI 0.3.1 are recognized. Only that exact clock prefix is removed
before the JSON/tool-result guards; payloads remain excluded from status matching.
The tray is not a security sandbox for the commands Desktop Commander executes.

Each agent is created atomically inside its own Windows Job Object. Creation or cleanup
failure stops recovery instead of falling back to an uncontained process. Normal
process descendants are covered; processes deliberately launched outside the job
through another Windows service are not a sandbox guarantee.

## Building from source

```powershell
dotnet test RemoteCommanderTray.sln
dotnet publish src/RemoteCommanderTray/RemoteCommanderTray.csproj -c Release -r win-x64   -o publish/win-x64
dotnet publish src/RemoteCommanderTray/RemoteCommanderTray.csproj -c Release -r win-arm64 -o publish/win-arm64
```

Each publish produces a single self-contained `RemoteCommanderTray.exe` (~50 MB).
Trimming stays off: WinForms is not trim-safe.

The full solution tests require Windows and run on native x64 and ARM64 CI with .NET 10.
Ubuntu CI also tests the portable .NET Core and separately exercises the Linux Beta package. The Core suite can run on Linux/macOS:

```sh
dotnet test tests/RemoteCommanderTray.Core.Tests/RemoteCommanderTray.Core.Tests.csproj -c Release
```

See [verification coverage](docs/verification.md) for automated cases, safeguards, and
manual release acceptance that is not implied by a green build.

### Layout

| Project | Target | Contents |
| --- | --- | --- |
| `src/RemoteCommanderTray.Core` | `net10.0` | Log parsing, state machine, supervisor, settings, logging, diagnostics |
| `src/RemoteCommanderTray` | `net10.0-windows` | WinForms tray UI, real process launching, job object, registry startup |
| [`linux/`](linux) | Linux Beta | Desktop control window and per-user systemd service |
| `tests/RemoteCommanderTray.Core.Tests` | `net10.0` | Deterministic lifecycle, parsing, privacy and settings tests |
| `tests/RemoteCommanderTray.Windows.Tests` | `net10.0-windows` | Actual Job Objects, registry adapters and STA tray controls |
| `tests/RemoteCommanderTray.ProcessProbe` | `net10.0` | Test-only synthetic children, no network or credentials |

The split is the point: status parsing and state rules are portable and unit-tested,
and the Windows-only code stays thin.

`src/RemoteCommanderTray/app.ico` is generated by `tools/generate-icon.py`; CI fails if the committed icon stops matching the
script. Tray status icons are drawn at runtime instead, so they follow the current DPI.

## Windows interface language

The Windows tray supports English and Simplified Chinese. Right-click the tray icon and select **Language / 语言** to follow Windows, use English, or use **简体中文**. The tray updates only `language` (`auto`, `en`, or `zh-CN`) in `settings.json` and keeps your other edits. Once saved, the language changes immediately without restarting the agent.

## Contributing

See [Contributing](CONTRIBUTING.md), [Coding standards](docs/CODING_STANDARDS.md), and the [Writing guide](docs/WRITING_GUIDE.md).

## Out of scope

No Desktop Commander GUI, file manager, terminal, MCP configuration editor, chat UI,
account management, auto-updater or multi-device dashboard. There is no macOS app.

## License

MIT. See [LICENSE](LICENSE).
