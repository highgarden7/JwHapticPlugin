param([ValidateSet('claude','codex')][string]$Source)
$ErrorActionPreference = 'SilentlyContinue'
$process = $null
try {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $env:SystemRoot 'System32\curl.exe'
    $info.Arguments = '-s -m 1 -X POST http://127.0.0.1:47801/agent/' + $Source + ' -H "Content-Type: application/json" --data-binary @-'
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    [void]$process.Start()
    $out = $process.StandardOutput.ReadToEndAsync()
    $err = $process.StandardError.ReadToEndAsync()
    [Console]::OpenStandardInput().CopyTo($process.StandardInput.BaseStream)
    $process.StandardInput.Close()
    if (-not $process.WaitForExit(1300)) { try { $process.Kill() } catch {} }
} catch {} finally { if ($process) { $process.Dispose() } }
exit 0