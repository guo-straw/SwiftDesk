[CmdletBinding()]
param([ValidateSet('Status','Enable','Disable')][string]$Action='Status')
$ErrorActionPreference='Stop'
if (!('SwiftDeskSessionStatus' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SwiftDeskSessionStatus {
    [DllImport("wtsapi32.dll",SetLastError=true)] public static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("wtsapi32.dll",SetLastError=true)] public static extern bool WTSEnableChildSessions(bool enabled);
    [DllImport("wtsapi32.dll",SetLastError=true)] public static extern bool WTSGetChildSessionId(out uint session);
}
'@
}
$enabled=$false
[uint32]$child=0
if (![SwiftDeskSessionStatus]::WTSIsChildSessionsEnabled([ref]$enabled)) { throw '系统拒绝查询子会话，请使用有权限的终端。' }
$active=[SwiftDeskSessionStatus]::WTSGetChildSessionId([ref]$child)
if ($Action -ne 'Status' -and $enabled -ne ($Action -eq 'Enable')) {
    if ($active) {throw '请先结束现有子会话。'}
    if (![SwiftDeskSessionStatus]::WTSEnableChildSessions($Action -eq 'Enable')) { throw '无法更改子会话设置，请确认 Windows 权限。' }
    if (![SwiftDeskSessionStatus]::WTSIsChildSessionsEnabled([ref]$enabled) -or $enabled -ne ($Action -eq 'Enable')) {throw '不能确认设置已生效。'}
}
[pscustomobject]@{ Enabled=$enabled; Parent=(Get-Process -Id $PID).SessionId; Child=if($active){$child}else{$null} }
