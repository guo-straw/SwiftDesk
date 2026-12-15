[CmdletBinding()]
param([string]$SocketPath)
$ErrorActionPreference = 'Stop'
$binary = @(Get-Command -Name codex.exe -CommandType Application)[0].Source
$start = [System.Diagnostics.ProcessStartInfo]::new()
$start.FileName = $binary
$start.Arguments = 'app-server proxy'
if ($SocketPath) {
    if ($SocketPath.Contains('"')) { throw 'Invalid socket path.' }
    $start.Arguments += ' --sock "' + $SocketPath + '"'
}
$start.UseShellExecute = $false
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.CreateNoWindow = $true
$proxy = [System.Diagnostics.Process]::Start($start)
try {
    $proxy.StandardInput.WriteLine('{"id":1,"method":"initialize","params":{"clientInfo":{"name":"swiftdesk_refresh","version":"1.2.0"},"capabilities":{"experimentalApi":true}}}')
    $proxy.StandardInput.Flush()
    $deadline = [System.Diagnostics.Stopwatch]::StartNew()
    $expected = 1
    while ($true) {
        $next = $proxy.StandardOutput.ReadLineAsync()
        if (!$next.Wait([Math]::Max(0,15000-[int]$deadline.ElapsedMilliseconds))) {
            throw 'No reply from the running Codex server. No new server was launched.'
        }
        if ($null -eq $next.Result) { throw 'No running Codex control socket available. Reopen Codex to load the updated configuration.' }
        $reply = ConvertFrom-Json -InputObject $next.Result
        if ($reply.id -ne $expected -or $reply.method) { continue }
        if ($reply.error) { throw 'Codex did not accept the refresh. Check the current app server version.' }
        if ($expected -eq 2) {
            Write-Output 'Codex queued an MCP configuration refresh. Check /mcp for swiftdesk in the intended session.'
            break
        }
        $proxy.StandardInput.WriteLine('{"method":"initialized"}')
        $proxy.StandardInput.WriteLine('{"id":2,"method":"config/mcpServer/reload"}')
        $proxy.StandardInput.Flush()
        $expected = 2
    }
} finally {
    $proxy.StandardInput.Close()
    if (!$proxy.WaitForExit(1500)) { $proxy.Kill() }
    $proxy.Dispose()
}
