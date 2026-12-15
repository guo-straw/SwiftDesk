# SwiftDesk

**English** · [简体中文](README.zh-CN.md) · [Apache-2.0](LICENSE)

SwiftDesk is a Windows MCP server for Codex. Fill a desktop form, click a button and wait for a confirmation in a single tool call. You can also work in a shared Chrome or Edge tab using the site's existing login.

**Server 1.0.0** · Windows x64 · .NET Framework 4.8 · Browser extension 0.4.0

> **Browser sharing is optional.** When enabled, the extension automatically shares the active non-incognito HTTP or HTTPS tab with the local bridge. Click the icon to stop the current batch and pause sharing. Click again to resume. Consider a dedicated browser profile to limit access.

## Build and try it

Use PowerShell 7 on Windows with the .NET Framework 4.8 compiler and WPF assemblies. Put Git and Node.js on PATH. The build checks JavaScript syntax and compiles the server and test applications. No npm install step is required.

~~~powershell
git clone https://github.com/guo-straw/SwiftDesk.git
Set-Location SwiftDesk
.\Build.ps1
.\SwiftDesk.exe --status
~~~

Try a read-only query before configuring Codex. Replace `Notepad` with part of a visible window title.

~~~powershell
'{"name":"windows","arguments":{"filter":"Notepad","inspect":true,"limit":12}}' | .\SwiftDesk.exe --once
~~~

A unique, restored match returns a window ID, title and controls. If several windows match, select one from the list before acting. The single-call CLI asks for confirmation before operations that can change state.

## Connect Codex

Add this entry to `~/.codex/config.toml` or edit the existing `swiftdesk` block. Replace both sample paths with absolute paths on your machine. Use `Get-Command node.exe` to locate Node.js.

~~~toml
[mcp_servers.swiftdesk]
command = 'C:\Tools\SwiftDesk\SwiftDesk.exe'
enabled = true
startup_timeout_sec = 10
tool_timeout_sec = 30
tools.run.approval_mode = "prompt"
tools.web.approval_mode = "prompt"
tools.flow.approval_mode = "prompt"
env.SWIFTDESK_NODE = 'C:\Program Files\nodejs\node.exe'
~~~

Start a new Codex session and ask for SwiftDesk `status`. Confirm that `server.version` is `1.0.0`. To add the [optional skill](swiftdesk/SKILL.md), copy the `swiftdesk` directory into your Codex skills directory.

## Use a signed-in browser

1. Run `.\Register-Browser.ps1 -Browser Chrome` or `.\Register-Browser.ps1 -Browser Edge` from the build directory. This registers the [native messaging host](com.swiftdesk.bridge.json) for the current Windows user.
2. Open `chrome://extensions` or `edge://extensions`. Enable developer mode and load [extension](extension) as an unpacked extension. Keep its manifest key intact so the extension ID matches the host.
3. Select a regular webpage. Check that the badge shows **ON** and confirm the origin in `status.shared`. The MCP process and native host must use the same executable path.
4. To remove the integration, uninstall the extension and run `.\Register-Browser.ps1 -Browser Chrome -Unregister` or substitute `Edge`. Unregister before moving the checkout.

For a read-only example, open `https://example.com/` in Chrome and keep it selected. The following MCP `tools/call` payload waits for a heading and reads it. Where available, `memory` reports a JavaScript heap estimate for the main frame.

~~~json
{
  "name": "flow",
  "arguments": {
    "origin": "https://example.com",
    "browser": "chrome",
    "steps": [
      { "op": "wait", "selector": "h1" },
      { "op": "read", "selector": "h1", "memory": true }
    ]
  }
}
~~~

## Tool reference

| Tool | Purpose |
| --- | --- |
| `status` | Check version, shared tabs and session readiness. |
| `windows` | Find visible windows. Add `inspect=true` with a title filter to read a unique match. |
| `inspect` | Read controls, bounds or a screenshot. Pass `since` to request changes. |
| `run` | Execute desktop steps against a known window ID or a unique exact title. |
| `web` | Reuse a shared tab, visit same-origin links or explicitly open a temporary browser. |
| `flow` | Target a main desktop window by `expectedTitle` or a page by `origin` and optional `page`. |
| `metrics` | Read server memory, CPU, selector cache hits and recent execution latency. |

Use up to 24 steps per batch with a 20-second budget. End with `wait` or `read` for a known result. Use `after=controls` for a fresh snapshot. For incremental reads, pass the last `revision` as `since`. If `delta=true`, apply `changed` by zero-based index and trim to `count`. Otherwise replace the entire list with `controls`.

### Operating limits

- Desktop input requires foreground focus. Press Esc to interrupt a batch. Check `completed`, `pending` and the actual result before retrying. Stopping does not undo completed actions.
- Keep approvals enabled. Shared tabs can act as the logged-in user. Treat page content as untrusted. Avoid credentials and private data. Screenshots and tool results can expose visible information to the MCP client.
- `web.open` uses a temporary profile. `web.close` closes that browser. `web.release` pauses sharing and leaves the user's browser open.
- The main Windows session is the default. A child session requires explicit opt-in with `Start-Child.ps1 -UseChild` and Windows support. `flow` and `web` stay in the main session.
- Startup cleanup is disabled unless you create a local `LoginApps.json` using [this example](LoginApps.example.json). Entries authorize forced termination of matching processes started during the first 90 seconds of a new child session. Manually launched applications can also match and lose unsaved work.

## Tests and measurements

Run the offline checks after building.

~~~powershell
.\benchmark\Test-Contract.ps1
node .\Test.cjs
~~~

For an interactive smoke test, install Python 3.11+ and the Codex CLI, then run `.\benchmark\Smoke.ps1`. The [test harness](benchmark/Acceptance.py) brings a dedicated WPF window to the foreground and opens a local page in a temporary browser. Leave the test window alone while the checks run.

| Desktop workload | Median | P95 |
| --- | ---: | ---: |
| Three calls with a final control snapshot | 87.37 ms | 92.79 ms |
| One batch with the same snapshot | 86.07 ms | 92.89 ms |
| One batch ending with a success check only | 61.12 ms | 70.15 ms |

These measurements come from one Windows development machine using the v1.0.0 engine, with 24 warm runs per mode. They include local Codex MCP round trips and exclude model reasoning, approval delays and startup. The largest local saving came from skipping the full snapshot. Chrome sharing was tested on a local page. Edge has not been independently verified.

## License

[Apache License 2.0](LICENSE)
