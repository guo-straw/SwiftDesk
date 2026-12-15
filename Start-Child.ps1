[CmdletBinding()]
param([switch]$UseChild,[switch]$WithProbe,[string]$ProbeDirectory,[switch]$ConnectOnly,[switch]$Preview,
      [string]$App)
$ErrorActionPreference='Stop'
if(!$UseChild){throw '默认使用主会话。明确需要子会话时请加 -UseChild。'}
if($App -and $App -notin 'Notepad','InputProbe') {
    $file=Join-Path $PSScriptRoot 'LoginApps.json'
    if(!(Test-Path -LiteralPath $file)){throw '请先在 LoginApps.json 中配置需要启动的应用。'}
    $entry=@(Get-Content -LiteralPath $file -Raw -Encoding utf8 | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object app -eq $App)
    if($entry.Count -ne 1){throw '请在 LoginApps.json 中为该名称指定一个应用。'}
    $configuredPath=[Environment]::ExpandEnvironmentVariables($entry[0].path)
}
$state=& "$PSScriptRoot\ChildSession.ps1"
if (!$state.Enabled) {throw '请先运行 ChildSession.ps1 -Action Enable 启用 Windows 子会话。'}
if (!$state.Child) {
    $live=Get-Process -Name DesktopHost -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$PSScriptRoot\DesktopHost.exe" }
    if (!$live) {
        $live=Start-Process -FilePath "$PSScriptRoot\DesktopHost.exe" -WindowStyle Hidden -ArgumentList '--use-child' -PassThru
    }
    if ($ConnectOnly) { Write-Output '已请求连接本机子会话，如有 Windows 登录提示，请本人完成。'; return }
    for ($n=0; $n -lt 90 -and !$state.Child; $n++) {
        Start-Sleep -Milliseconds 1000
        if ($live.HasExited) { throw '连接窗口已关闭，请检查本机子会话设置。' }
        $state=& "$PSScriptRoot\ChildSession.ps1"
    }
}
if (!$state.Child -or $state.Child -eq $state.Parent) {throw 'Windows 尚未完成子会话登录。请完成确认后再启动执行端。'}
if ($ConnectOnly) { $state; return }
$childId=[int]$state.Child
$parentId=[int]$state.Parent
$identity=[Security.Principal.WindowsIdentity]::GetCurrent().Name
$service=New-Object -ComObject Schedule.Service
$service.Connect()
$folder=$service.GetFolder('\')
function Start-InChildSession([string]$Program,[string]$Arguments) {
    $interactiveToken=3
    $create=2
    $useSession=4
    $execAction=0
    $taskName='SwiftDesk.Interactive.'+[guid]::NewGuid().ToString('N')
    $def=$service.NewTask(0)
    $def.RegistrationInfo.Description='仅用于在当前用户的本机子会话中启动 SwiftDesk。无触发器，启动后立即注销注册。'
    $def.Principal.UserId=$identity
    $def.Principal.LogonType=$interactiveToken
    $def.Principal.RunLevel=0
    $def.Settings.DisallowStartIfOnBatteries=$false
    $def.Settings.StopIfGoingOnBatteries=$false
    $def.Settings.ExecutionTimeLimit='PT0S'
    $action=$def.Actions.Create($execAction)
    $expectedPath=if([IO.Path]::IsPathRooted($Program)){$Program}else{Join-Path $PSScriptRoot $Program}
    $action.Path=if($Program -eq 'SwiftDesk.exe'){Join-Path $PSScriptRoot 'DesktopHost.exe'}else{$expectedPath}
    $action.WorkingDirectory=Split-Path -Parent $action.Path
    $action.Arguments=$Arguments
    if((& "$PSScriptRoot\ChildSession.ps1").Child -ne $childId){throw '目标子会话发生变化，请检查状态。'}
    $task=$folder.RegisterTaskDefinition($taskName,$def,$create,$identity,$null,$interactiveToken)
    try {
        $instance=$task.RunEx($null,$useSession,$childId,$identity)
        for($n=0;$n -lt 32;$n++) {
            Start-Sleep -Milliseconds 200
            $p=Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Program)) -ErrorAction SilentlyContinue |
              Where-Object { $_.SessionId -eq $childId -and $_.Path -eq $expectedPath }
            if ($p) { return $p.Id }
        }
        throw "子会话未能启动 $Program，请检查交互登录是否完成。"
    } finally {
        $folder.DeleteTask($taskName,0)
    }
}
$exe=Join-Path $PSScriptRoot 'SwiftDesk.exe'
function Get-ChildState {
    $result=& $exe --status | ConvertFrom-Json
    ($result.content[0].text | ConvertFrom-Json).child
}
if (!(Get-ChildState).ready) {
    $workerId=Start-InChildSession 'SwiftDesk.exe' "--worker $childId $parentId"
    Write-Output "子会话执行端 $workerId"
}
if ($Preview) {
    $viewer=Get-Process -Name DeskPreview -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $parentId }
    if (!$viewer) {
        $source=Start-InChildSession 'DeskPreview.exe' "source $parentId $childId"
        $viewer=Start-Process -FilePath "$PSScriptRoot\DeskPreview.exe" -ArgumentList "view $parentId $childId" -WindowStyle Normal -PassThru
        Write-Output "预览进程 $($viewer.Id)，画面来源 $source"
    }
}
if ($App -eq 'InputProbe') {
    $WithProbe=$true
    if(!$ProbeDirectory){
        $ProbeDirectory=(New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('SwiftDeskProbe-'+[guid]::NewGuid().ToString('N')))).FullName
    }
} elseif ($App) {
    $path=if($App -eq 'Notepad'){Join-Path $env:SystemRoot 'System32\notepad.exe'}else{
        $configuredPath
    }
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw '未找到该应用，请检查 LoginApps.json 中的程序位置。'}
    $anchor=Get-Process winlogon | Where-Object SessionId -eq $childId
    if($App -ne 'Notepad'){
        $readyAt=$anchor.StartTime.AddSeconds(94)
        if((Get-Date) -lt $readyAt) { Write-Output '正在等本轮登录清理结束，随后启动指定应用。' }
        while((Get-Date) -lt $readyAt){ Start-Sleep -Milliseconds 500 }
    }
    $name=[IO.Path]::GetFileNameWithoutExtension($path)
    $existing=Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $childId -and $_.Path -eq $path }
    if($existing){ Write-Output "$App 已在子会话内运行。" }
    else {
        $other=Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $parentId -and $_.Path -eq $path }
        if($other -and $App -ne 'Notepad'){throw '主桌面已运行该应用，尚未验证该应用能否跨会话独立运行。'}
        $appId=Start-InChildSession $path ''
        Write-Output "已在子会话 $childId 启动 $App，进程 $appId"
    }
}
if ($WithProbe) {
    $dir=(Resolve-Path -LiteralPath $ProbeDirectory).Path
    $oldProbe=Get-Process -Name 'InputProbe' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $childId -and $_.Path -eq "$PSScriptRoot\InputProbe.exe" }
    if ($oldProbe) {throw '上次探针还在运行，请等待它关闭后再执行测试。'}
    $probeId=Start-InChildSession 'InputProbe.exe' ('child '+$childId+' "' + (Join-Path $dir 'child.log') + '"')
    [IO.File]::WriteAllText((Join-Path $dir 'probe.pid'),[string]$probeId)
    Write-Output "子会话测试窗口 $probeId"
}
for ($n=0; $n -lt 12; $n++) {
    $stateNow=Get-ChildState
    if ($stateNow.ready) { break }
    Start-Sleep -Milliseconds 200
}
$stateNow
