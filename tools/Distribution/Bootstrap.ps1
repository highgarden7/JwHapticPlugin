param([switch]$CheckOnly, [switch]$DownloadOnly, [switch]$FunctionsOnly)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # Windows PowerShell 5 progress rendering can severely slow large downloads.

function Test-DesktopRuntime {
    param([string]$DotnetRoot, [version]$Minimum = '8.0.0')
    foreach ($framework in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
        $base = Join-Path $DotnetRoot ('shared/' + $framework)
        if (-not (Test-Path -LiteralPath $base)) { return $false }
        $found = @(Get-ChildItem -LiteralPath $base -Directory | Where-Object {
            $version = $null
            [version]::TryParse($_.Name, [ref]$version) -and $version.Major -eq 8 -and $version.Minor -eq 0 -and $version -ge $Minimum -and
            (Test-Path -LiteralPath (Join-Path $_.FullName $(if ($framework -eq 'Microsoft.NETCore.App') { 'coreclr.dll' } else { 'PresentationFramework.dll' })))
        })
        if ($found.Count -eq 0) { return $false }
    }
    return $true
}
function Get-DotnetRoot {
    $programFiles = [Environment]::GetEnvironmentVariable('ProgramW6432')
    if (-not $programFiles) { $programFiles = [Environment]::GetFolderPath('ProgramFiles') }
    return (Join-Path $programFiles 'dotnet')
}
function Get-DesktopInstaller {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $metadata = Invoke-RestMethod -Uri 'https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json' -TimeoutSec 60
    $release = $metadata.releases | Where-Object { $_.windowsdesktop -and $_.windowsdesktop.version -match '^8\.0\.\d+$' } | Select-Object -First 1
    $file = $release.windowsdesktop.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'windowsdesktop-runtime-win-x64.exe' } | Select-Object -First 1
    if (-not $file -or $file.hash -notmatch '^[a-fA-F0-9]{128}$') { throw 'Microsoft runtime metadata is missing or invalid.' }
    $uri = [uri]$file.url
    if ($uri.Scheme -ne 'https' -or $uri.Host -notin @('builds.dotnet.microsoft.com', 'download.visualstudio.microsoft.com', 'download.microsoft.com')) { throw 'Unexpected runtime download location.' }
    return [pscustomobject]@{ version = $release.windowsdesktop.version; url = $file.url; hash = $file.hash }
}
function Save-VerifiedInstaller {
    param($Installer, [string]$Destination)
    Write-Host ('Downloading Microsoft .NET Desktop Runtime ' + $Installer.version + ' (x64)...')
    Invoke-WebRequest -UseBasicParsing -Uri $Installer.url -OutFile $Destination -TimeoutSec 600
    if ((Get-FileHash -LiteralPath $Destination -Algorithm SHA512).Hash -ine $Installer.hash) { throw 'Runtime download checksum mismatch. The installer was not executed.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $Destination
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation(?:,|$)') { throw 'The runtime installer does not have a valid Microsoft signature.' }
    Write-Host 'PASS: Microsoft SHA512 and Authenticode signature.'
}
if ($FunctionsOnly) { return }
try {
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'This bundle requires 64-bit Windows.' }
    $dotnetRoot = Get-DotnetRoot
    if ($CheckOnly) { Write-Output ('DesktopRuntimeInstalled=' + (Test-DesktopRuntime $dotnetRoot)); exit 0 }
    if ($DownloadOnly -or -not (Test-DesktopRuntime $dotnetRoot)) {
        $installer = Get-DesktopInstaller
        $downloadFolder = Join-Path ([IO.Path]::GetTempPath()) ('JwHaptic-runtime-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $downloadFolder | Out-Null
        $download = Join-Path $downloadFolder ('windowsdesktop-runtime-' + $installer.version + '-win-x64.exe')
        try {
            Save-VerifiedInstaller $installer $download
            if ($DownloadOnly) { Write-Output 'PASS: runtime download verification only; no installation performed.'; exit 0 }
            Write-Host 'Installing .NET Desktop Runtime. Please approve the Windows administrator prompt.'
            $process = Start-Process -FilePath $download -ArgumentList @('/install', '/passive', '/norestart') -Verb RunAs -PassThru -Wait -WindowStyle Hidden
            if ($process.ExitCode -notin @(0, 3010, 1641)) { throw ('Runtime installation failed or was cancelled. Exit code: ' + $process.ExitCode) }
            if (-not (Test-DesktopRuntime $dotnetRoot)) { throw 'Runtime installation could not be confirmed. Restart Windows if requested, then run START again.' }
        }
        finally { if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download -Force } }
    }
    $launcher = Join-Path $PSScriptRoot 'Setup/Start-JwHaptic.exe'
    if (-not (Test-Path -LiteralPath $launcher)) { throw 'Extract the entire ZIP before running START-JwHaptic.cmd.' }
    $env:DOTNET_ROOT_X64 = $dotnetRoot
    Start-Process -FilePath $launcher -ArgumentList @('--bundle-root', ('"' + $PSScriptRoot + '"')) -WorkingDirectory $PSScriptRoot
}
catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    if (-not $CheckOnly -and -not $DownloadOnly) {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show($_.Exception.Message + "`r`n`r`nInternet access is required for the first runtime installation. You can also install .NET 8 Desktop Runtime x64 from https://dotnet.microsoft.com/download/dotnet/8.0 and run START again.", 'highgardenHaptic startup') | Out-Null
    }
    exit 1
}
