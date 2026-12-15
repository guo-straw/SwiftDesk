#requires -Version 7
[CmdletBinding()]
param(
    [switch]$UseChild,
    [ValidateSet('Check','ReadOnly','Main','Pair')][string]$Mode='Check',
    [string]$Results=(Join-Path ([IO.Path]::GetTempPath()) ('SwiftDeskBench-'+[guid]::NewGuid().ToString('N'))),
    [string]$CodexPath=@(Get-Command codex.exe -CommandType Application)[0].Source
)
$ErrorActionPreference='Stop'
if($Mode -eq 'Pair' -and !$UseChild){throw '双会话测试需明确指定 -UseChild。'}
$oldHome=$env:SWIFT_RESULTS
$oldApp=$env:SD_CODEX
$oldBin=$env:SWIFT_BIN
$dir=New-Item -Path $Results -ItemType Directory -ErrorAction Stop
try {
    $env:SWIFT_RESULTS=$dir.FullName
    $env:SD_CODEX=$CodexPath
    $env:SWIFT_BIN=$PSScriptRoot
    if($Mode -eq 'Pair') {
        & "$PSScriptRoot\Start-Child.ps1" -UseChild -WithProbe -ProbeDirectory $dir.FullName
    }
    if($Mode -in 'Main','Pair') {
        Write-Output '只在专用测试窗口内发送合成按键和点击。测试期间请暂时不要操作键鼠。'
    }
    if($Mode -eq 'ReadOnly') {
        & python -B -u "$PSScriptRoot\benchmark\readbench.py"
    } else {
        & python -B -u "$PSScriptRoot\benchmark\test.py" $Mode.ToLowerInvariant()
    }
    if($LASTEXITCODE -ne 0) { throw '未通过验证。请检查输出条目和窗口焦点。' }
} finally {
    $probeIdPath=Join-Path $dir.FullName 'probe.pid'
    if($Mode -eq 'Pair' -and (Test-Path -LiteralPath $probeIdPath)){
        $owned=Get-Process -Id ([int][IO.File]::ReadAllText($probeIdPath)) -ErrorAction SilentlyContinue
        if($owned -and $owned.Path -eq "$PSScriptRoot\InputProbe.exe" -and $owned.SessionId -eq (& "$PSScriptRoot\ChildSession.ps1").Child){
            $owned | Stop-Process
        }
    }
    $env:SWIFT_RESULTS=$oldHome
    $env:SWIFT_BIN=$oldBin
    $env:SD_CODEX=$oldApp
}
