#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Origin,
    [ValidateSet('chrome','edge')][string]$Browser='chrome'
)
$ErrorActionPreference='Stop'
$engine=if ($Browser -eq 'chrome') {'chrome'} else {'msedge'}
$brand=if ($Browser -eq 'chrome') {'Google Chrome'} else {'Microsoft Edge'}
$service=Join-Path $PSScriptRoot 'SwiftDesk.exe'
function Get-SharedTarget {
    $reply=& $service --status | ConvertFrom-Json
    if ($reply.isError) { throw '连接失败，请检查共享图标是否显示 ON。' }
    $state=$reply.content[0].text | ConvertFrom-Json
    $target=@($state.shared | Where-Object { $_.origin -ceq $Origin -and $_.browser -eq $Browser })
    if ($target.Count -ne 1 -or !$target[0].title) { throw '请切回指定网站，确认网页已加载且共享显示 ON。' }
    $target[0]
}
$target=Get-SharedTarget
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
if (!('SwiftDeskFocus' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SwiftDeskFocus {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@
}
$root=[Windows.Automation.AutomationElement]::RootElement
$all=[Windows.Automation.Condition]::TrueCondition
$kids=[Windows.Automation.TreeScope]::Children
function Get-BrowserWindows {
    foreach ($window in $root.FindAll($kids,$all)) {
        if ($window.Current.ClassName -like 'Chrome_WidgetWin*' -and
            (Get-Process -Id $window.Current.ProcessId -ErrorAction SilentlyContinue).ProcessName -eq $engine) { $window }
    }
}
$titlePattern='^'+[regex]::Escape($target.title)+' .*[–-] .*'+[regex]::Escape($brand)+'$'
$windowList=@(Get-BrowserWindows | Where-Object { $_.Current.Name -match $titlePattern })
if ($windowList.Count -ne 1) { throw '无法唯一定位目标窗口，请确保目标页在浏览器前台且标题未被截断。' }
$owner=$windowList[0].Current.ProcessId
function Get-BrowserTaskWindow {
    Get-BrowserWindows | Where-Object { $_.Current.ProcessId -eq $owner -and $_.Current.Name -match '^(任务管理器|浏览器任务管理器|Task Manager|Browser Task Manager)(\s*[-–—:]|$)' }
}
$taskWindow=Get-BrowserTaskWindow
$opened=$false
if (!$taskWindow) {
    $handle=[IntPtr]$windowList[0].Current.NativeWindowHandle
    [void][SwiftDeskFocus]::SetForegroundWindow($handle)
    Start-Sleep -Milliseconds 220
    if ([SwiftDeskFocus]::GetForegroundWindow() -ne $handle -or $windowList[0].Current.Name -notmatch $titlePattern) {
        throw '请先将指定浏览器窗口置于前台。'
    }
    [System.Windows.Forms.SendKeys]::SendWait('+{ESC}')
    Start-Sleep -Milliseconds 1400
    $taskWindow=Get-BrowserTaskWindow
    $opened=$true
}
if (!$taskWindow) { throw '没有找到浏览器任务管理器，请用 Shift+Esc 打开后重试。' }
try {
    $rowPattern='^(标签页|选项卡|Tab)\s*[:：]\s*'+[regex]::Escape($target.title)+'$'
    $rowType=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::DataItem)
    $matchesByTitle=@($taskWindow.FindAll([Windows.Automation.TreeScope]::Descendants,$rowType) | Where-Object { $_.Current.Name -cmatch $rowPattern })
    if ($matchesByTitle.Count -ne 1) { throw '无法唯一匹配标签页，请检查同名页面以及任务管理器中的筛选条件。' }
    $row=[Windows.Automation.TreeWalker]::RawViewWalker.GetParent($matchesByTitle[0])
    $ids=@($row.FindAll($kids,$rowType) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match '^\d+$' })
    if ($ids.Count -ne 1) { throw '请在浏览器任务管理器中显示进程 ID 列，确保能唯一识别进程。' }
    $renderer=Get-Process -Id ([int]$ids[0])
    if ($renderer.ProcessName -ne $engine -or $renderer.Parent.Id -ne $owner) { throw '渲染进程已变化，请重新采样。' }
} finally {
    if ($opened) { $taskWindow.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close() }
}
Start-Sleep -Milliseconds 350
$after=Get-SharedTarget
if ($target.title -cne $after.title) { throw '采样期间网页已切换，请在目标页稳定后重新采样。' }
$renderer.Refresh()
[pscustomobject]@{
    scope='tabRendererProcess'
    sampledAt=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    processId=$renderer.Id
    processStarted=$renderer.StartTime.ToUniversalTime().ToString('o')
    workingSetBytes=$renderer.WorkingSet64
    privateBytes=$renderer.PrivateMemorySize64
    peakWorkingSetSinceProcessStart=$renderer.PeakWorkingSet64
} | ConvertTo-Json -Compress
