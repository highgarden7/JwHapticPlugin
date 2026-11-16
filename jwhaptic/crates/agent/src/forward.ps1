param([ValidateSet('claude','codex')][string]$Source)
$ErrorActionPreference = 'SilentlyContinue'
try {
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = 'curl.exe'
    $start.Arguments = '-s -m 1 -X POST http://127.0.0.1:47801/agent/' + $Source + ' -H "Content-Type: application/json" --data-binary @-'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $start
    if ($process.Start()) {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        [Console]::OpenStandardInput().CopyTo($process.StandardInput.BaseStream)
        $process.StandardInput.Close()
        if (-not $process.WaitForExit(1300)) { $process.Kill() }
        $process.Dispose()
    }
} catch {}
exit 0
