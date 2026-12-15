param([string]$Results,[string]$CodexPath=@(Get-Command codex.exe -CommandType Application)[0].Source,[string]$NodePath=@(Get-Command node.exe -CommandType Application)[0].Source)
$ErrorActionPreference='Stop'
$env:SWIFT_RESULTS=$Results
$env:SD_CODEX=$CodexPath
$env:SWIFTDESK_NODE=$NodePath
python -B -u "$PSScriptRoot\Acceptance.py"
if($LASTEXITCODE){throw '验收没有完成，请检查失败用例。'}
