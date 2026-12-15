#requires -Version 7
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Chrome','Edge')][string]$Browser='Chrome',
    [switch]$Unregister
)
$ErrorActionPreference='Stop'
$vendor=if($Browser -eq 'Chrome'){'Google\Chrome'}else{'Microsoft\Edge'}
$key="HKCU:\Software\$vendor\NativeMessagingHosts\com.swiftdesk.bridge"
$manifest=Join-Path $PSScriptRoot 'com.swiftdesk.bridge.json'
$current=if(Test-Path -LiteralPath $key){(Get-Item -LiteralPath $key).GetValue('')}
if($current -and $current -ne $manifest){
    throw "SwiftDesk is registered elsewhere for $Browser. Unregister the previous copy first."
}
if($Unregister){
    if($current -and $PSCmdlet.ShouldProcess($key,'Unregister SwiftDesk for this user')){
        Remove-ItemProperty -LiteralPath $key -Name '(default)'
    }
    return
}
if(!(Test-Path -LiteralPath "$PSScriptRoot\SwiftDesk.exe" -PathType Leaf)){throw 'Build SwiftDesk first with .\Build.ps1.'}
if($PSCmdlet.ShouldProcess($manifest,"Register SwiftDesk in $Browser for this user")){
    if(!(Test-Path -LiteralPath $key)){New-Item -Path $key -Force | Out-Null}
    Set-Item -LiteralPath $key -Value $manifest
}
