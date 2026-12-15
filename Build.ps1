$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$references = @('System.Web.Extensions.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'WPF\UIAutomationClient.dll', 'WPF\UIAutomationTypes.dll', 'WPF\WindowsBase.dll')
$compilerArguments = foreach ($file in $references) { '/reference:' + (Join-Path $framework $file) }
Push-Location -LiteralPath $PSScriptRoot
try {
    foreach ($js in @('Browser.cjs','extension/PageStep.js','extension/Worker.js')) {
        & node.exe --check $js
        if ($LASTEXITCODE -ne 0) { throw "Invalid script: $js" }
    }
    & "$framework\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /out:SwiftDesk.exe @compilerArguments /resource:assets\Otter-v3.png,SwiftDesk.Otter.png /resource:assets\Otter-Ready.png,SwiftDesk.Ready.png /resource:assets\Otter-Props.png,SwiftDesk.Props.png PetMotion.cs Feedback.cs PetArt.cs PetWindow.cs Server.cs Activity.cs ControlMemory.cs Contract.cs Desktop.cs InputPriority.cs Input.cs Browser.cs ChangeSignal.cs TabBridge.cs ChildLink.cs
    if ($LASTEXITCODE -ne 0) { throw 'SwiftDesk build failed.' }
    & "$framework\csc.exe" /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /warnaserror+ /reference:System.Web.Extensions.dll /out:DesktopHost.exe SessionHost.cs LoginCleanup.cs
    if ($LASTEXITCODE -ne 0) { throw 'DesktopHost build failed.' }
    foreach ($name in @("InputProbe","DeskPreview")) {
        & "$framework\csc.exe" /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ /warnaserror+ "/out:$name.exe" "$name.cs"
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $name" }
    }
    & "$framework\csc.exe" /nologo /platform:x64 /target:winexe /codepage:65001 /out:benchmark\Fixture.exe "/reference:$framework\WPF\WindowsBase.dll" "/reference:$framework\WPF\PresentationFramework.dll" "/reference:$framework\WPF\PresentationCore.dll" "/reference:$framework\System.Xaml.dll" benchmark\Fixture.cs
    if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
    Get-FileHash -Algorithm SHA256 -LiteralPath '.\SwiftDesk.exe','.\Browser.cjs','.\extension\PageStep.js','.\extension\Worker.js'
} finally {
    Pop-Location
}
