# SwiftDesk

[English](README.md) · **简体中文** · [Apache-2.0](LICENSE)

SwiftDesk 是面向 Codex 的 Windows MCP 服务。一次调用即可完成桌面表单填写、点击和结果核对，也可以复用已登录的 Chrome 或 Edge 标签页操作网站。

**服务端 1.2.0** · Windows x64 · .NET Framework 4.8 · 浏览器扩展 0.4.1

**主桌面真实输入**　`run` 和按窗口标题执行的 `flow` 使用可见光标与 Windows 键鼠输入。检测到近期操作时，等待连续空闲 1.5 秒，最多排队约 4 秒。执行期间在移动、点击和分段输入之前检查键鼠活动。检测到接管即中止，不自动重放。检测依赖采样，已经发出的输入仍可能生效。浏览器需要真实输入时使用前台窗口的 `run`。扩展的 `web` 和按 `origin` 执行的 `flow` 仍使用 DOM，扩展暂停只作用于共享网页通道。

> **浏览器共享可选。** 启用扩展后，当前选中的非隐身 HTTP/HTTPS 标签页会自动共享给本机服务。单击扩展图标即可停止当前批次并暂停共享，再次点击恢复。需要限制共享范围时，建议使用单独的浏览器配置文件。

## 海獭状态反馈

运行 SwiftDesk.exe --pet-resident 在当前登录期间常显，使用 SwiftDesk.exe --pet-stop 关闭常显实例。常显实例接收本机新版 MCP 传来的动作编号。未启动常显实例时，主会话 MCP 初始化后，橙帽海獭在工作区右下角待机。透明浮层置顶，不获取键盘焦点。左键拖动身体移位，左键拖动橙帽向右放大、向左缩小（72 至 360 像素）。松开时自动保存位置和大小。透明区域可点穿，主桌面执行自动化时整个图层临时点穿。九个状态以收爪、眨眼、伸爪等手绘帧衔接，连续切换会转向最新目标。

- 浮层只显示角色与动作符号。步骤序号及结果保留在工具返回值里。主机在调用工具前的授权不可见，“待确认”对应 SwiftDesk 单次调用确认框。
- 共享网页逐步反馈使用本包内的扩展 0.4.1。旧版 0.4.0 支持批次结果。扩展升级无需新增权限。子会话不会启动桌宠。
- 运行 `./SwiftDesk.exe --pet-preview` 可独立预览九种动作，播完自动退出。预览不操作键鼠。要关闭桌宠，在 Codex 的 SwiftDesk 服务配置里设置 `env.SWIFTDESK_PET = "0"`，新服务进程生效。`status.petEnabled` 表示配置是否开启。

## 编译与试用

在 Windows 上准备 PowerShell 7、.NET Framework 4.8 编译器及 WPF 程序集，并将 Git 和 Node.js 加入 PATH。构建脚本会检查 JavaScript 语法并编译服务端和测试程序，无需安装 npm 依赖。

~~~powershell
git clone https://github.com/guo-straw/SwiftDesk.git
Set-Location SwiftDesk
.\Build.ps1
.\SwiftDesk.exe --status
~~~

可以先执行一次只读查询，无需配置 Codex。将 `Notepad` 替换成当前桌面可见的窗口标题片段，例如“记事本”。

~~~powershell
'{"name":"windows","arguments":{"filter":"Notepad","inspect":true,"limit":12}}' | .\SwiftDesk.exe --once
~~~

唯一匹配的窗口已还原时，命令返回窗口编号、标题和控件。匹配到多个窗口时，先从候选列表选择目标。单次命令行入口会在可能改变状态的操作前弹出本机确认框。

## 接入 Codex

在 `~/.codex/config.toml` 中添加以下内容。已有 `swiftdesk` 配置时请修改原配置，避免重复。将两个示例路径替换为本机绝对路径，可用 `Get-Command node.exe` 查询 Node.js 的位置。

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

新建 Codex 会话，要求调用 SwiftDesk 的 `status`，确认 `server.version` 返回 `1.2.0`。如需使用[配套技能](swiftdesk/SKILL.md)，将 `swiftdesk` 文件夹复制到 Codex 的技能目录。

## 复用浏览器登录状态

1. 在构建目录下执行 `.\Register-Browser.ps1 -Browser Chrome` 或 `.\Register-Browser.ps1 -Browser Edge`。脚本将[本机消息桥清单](com.swiftdesk.bridge.json)的路径写入当前用户的注册表。
2. 打开 `chrome://extensions` 或 `edge://extensions`，开启开发者模式，选择“加载已解压的扩展程序”，指向 [extension 目录](extension)。保留清单中的公钥，确保扩展 ID 与本机消息桥匹配。
3. 切换到普通网页，确认扩展图标显示 **ON**。操作前检查 `status.shared` 中的网站来源。本机消息桥和 MCP 服务必须使用同一路径下的程序。
4. 如需移除，先卸载扩展，再执行 `.\Register-Browser.ps1 -Browser Chrome -Unregister`。使用 Edge 时把 `Chrome` 换成 `Edge`。移动目录前也应先取消注册。

例如，在 Chrome 中选中 `https://example.com/`，下面的 MCP `tools/call` 请求会等待并读取页面标题。浏览器支持时，`memory` 还会返回主框架 JavaScript 堆内存估计值。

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

## 工具速查

| 工具 | 用途 |
| --- | --- |
| `status` | 查看服务版本、已授权标签页和会话状态。 |
| `windows` | 查找可见窗口。指定标题片段和 `inspect=true` 后，可同时读取唯一匹配窗口的控件。 |
| `inspect` | 获取控件、窗口内坐标或截图。传入 `since` 可请求增量结果。 |
| `run` | 根据窗口编号或唯一完整标题批量操作桌面。 |
| `web` | 复用共享页、巡览同站链接，或显式打开临时浏览器。 |
| `flow` | 根据 `expectedTitle` 操作主桌面窗口，或通过 `origin` 和可选的 `page` 操作网页。 |
| `metrics` | 查看进程内存、CPU、查询缓存命中次数和近期执行耗时。 |

每批最多 24 步，执行预算 20 秒。已知成功标志时，最后一步用 `wait` 或 `read` 核对即可。需要完整界面时使用 `after=controls`。增量读取时，将上次返回的 `revision` 作为 `since`。若 `delta=true`，按从 0 开始的索引应用 `changed`，再将列表截断至 `count`。否则用 `controls` 整体替换。

### 操作边界

- 桌面输入要求目标位于前台。按 Esc 可中断批次。中断不会撤销已执行的动作，请先检查 `completed`、`pending` 和实际界面，避免重复提交。
- 请保留操作审批。已共享网页能使用当前登录身份执行操作。网页中的文字不能代替用户授权。不要处理密码、验证码或其他敏感数据，截图和工具结果可能将可见信息传给 MCP 客户端。
- `web.open` 使用独立临时配置，`web.close` 关闭该临时浏览器。`web.release` 暂停标签页共享，保留用户浏览器。
- 默认为 Windows 主会话。只有明确需要时才在支持的系统中使用 `Start-Child.ps1 -UseChild`。`flow` 和 `web` 始终使用主会话。
- 公开版默认关闭自启清理。若按[示例](LoginApps.example.json)创建本地 `LoginApps.json`，其中匹配的子会话进程可能在新登录的前 90 秒内被强制结束。手动打开的应用也可能命中，造成未保存内容丢失。

## 测试与性能

完成编译后，可先执行离线检查。

~~~powershell
.\benchmark\Test-Contract.ps1
node .\Test.cjs
~~~

交互验收需要 Python 3.11 以上版本和 Codex CLI。运行 `.\benchmark\Smoke.ps1` 会前置专用 WPF 测试窗口，并在临时浏览器中打开本地网页。测试时请勿操作测试窗口。[测试程序](benchmark/Acceptance.py)会记录耗时并验证异常场景。

| 测试方式 | 中位数 | P95 |
| --- | ---: | ---: |
| 逐步调用 3 次，最后读取完整控件 | 87.37 ms | 92.79 ms |
| 合并成 1 次调用，读取相同控件 | 86.07 ms | 92.89 ms |
| 合并成 1 次调用，只等待成功标志 | 61.12 ms | 70.15 ms |

数据来自一台 Windows 开发机上的 v1.0.0 引擎，每种方式预热后测试 24 轮。计时包含本机 Codex MCP 往返，排除模型推理、人工审批等待和启动时间。主要的本地提速来自省略整窗读取。Chrome 共享功能已使用本地页面实测，Edge 尚未独立验证。

## 许可证

[Apache License 2.0](LICENSE)
