param(
    [string]$PresetPath = (Join-Path $env:APPDATA 'JwHapticMapper/config.json'),
    [string]$BundleName = ('JwHaptic-Windows-x64-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$artifacts = Join-Path $repo 'artifacts'
if ($BundleName -notmatch '^[A-Za-z0-9._-]+$') { throw 'BundleName must be a simple filename.' }
$bundle = [IO.Path]::GetFullPath((Join-Path $artifacts $BundleName))
if (-not $bundle.StartsWith($artifacts + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Output escaped artifacts directory.' }
if (Test-Path -LiteralPath $bundle) { throw "Output already exists: $bundle" }
if (-not (Test-Path -LiteralPath $PresetPath)) { throw 'Preset does not exist.' }
$preset = Get-Content -LiteralPath $PresetPath -Raw -Encoding utf8 | ConvertFrom-Json
if ($preset.version -notin @(2, 3, 4, 5, 6)) { throw 'A v2, v3, v4, v5 or v6 preset is required.' }
New-Item -ItemType Directory -Path $bundle -Force | Out-Null
foreach ($folder in @('App', 'Setup', 'Plugin', 'Preset', 'Licenses')) { New-Item -ItemType Directory -Path (Join-Path $bundle $folder) | Out-Null }
$payload = Join-Path $artifacts ($BundleName + '-plugin-build')
New-Item -ItemType Directory -Path (Join-Path $payload 'bin') -Force | Out-Null

# This separate build project compiles the unchanged plugin sources without the development link/reload targets.
dotnet build (Join-Path $PSScriptRoot 'PluginBuild/PluginBuild.csproj') -c Release -o (Join-Path $payload 'bin')
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }
Copy-Item -Path (Join-Path $repo 'src/package/*') -Destination $payload -Recurse
$plugin = Join-Path $bundle 'Plugin/JwHaptic_1_0.lplug4'
logiplugintool pack $payload $plugin
if ($LASTEXITCODE -ne 0) { throw 'Plugin pack failed.' }
logiplugintool verify $plugin
if ($LASTEXITCODE -ne 0) { throw 'Plugin verification failed.' }

dotnet publish (Join-Path $repo 'src/JwHapticMapper/JwHapticMapper.csproj') -c Release -r win-x64 --self-contained false -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $bundle 'App')
if ($LASTEXITCODE -ne 0) { throw 'Mapper publish failed.' }
dotnet publish (Join-Path $PSScriptRoot 'Launcher/Launcher.csproj') -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishTrimmed=false -p:PublishReadyToRun=false -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $bundle 'Setup')
if ($LASTEXITCODE -ne 0) { throw 'Launcher publish failed.' }

[IO.File]::WriteAllText((Join-Path $bundle 'Preset/config.json'), ($preset | ConvertTo-Json -Depth 30), [Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'USER-GUIDE.txt') -Destination (Join-Path $bundle 'README-KO.txt')
$nuget = Join-Path $env:USERPROFILE '.nuget/packages'
Copy-Item -LiteralPath (Join-Path $nuget 'wpf-ui/4.3.0/LICENSE.md') -Destination (Join-Path $bundle 'Licenses/WPF-UI-LICENSE.md')
Copy-Item -LiteralPath (Join-Path $nuget 'wpf-ui/4.3.0/ThirdPartyNotices.txt') -Destination (Join-Path $bundle 'Licenses/WPF-UI-ThirdPartyNotices.txt')
Copy-Item -LiteralPath (Join-Path $nuget 'wpf-ui.abstractions/4.3.0/LICENSE.md') -Destination (Join-Path $bundle 'Licenses/WPF-UI-Abstractions-LICENSE.md')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Bootstrap.ps1') -Destination (Join-Path $bundle 'Bootstrap.ps1')
[IO.File]::WriteAllLines((Join-Path $bundle 'START-JwHaptic.cmd'), (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'START-JwHaptic.cmd')), [Text.Encoding]::ASCII)
$start = Join-Path $bundle 'Setup/Start-JwHaptic.exe'
$verification = Start-Process -FilePath $start -ArgumentList @('--verify-bundle', ('"' + $bundle + '"')) -PassThru -Wait -WindowStyle Hidden
if ($verification.ExitCode -ne 0) { throw 'Bundle validation failed; see bundle-verify-error.txt.' }

$manifest = Get-ChildItem -LiteralPath $bundle -Recurse -File | ForEach-Object { [pscustomobject]@{ path = $_.FullName.Substring($bundle.Length + 1).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash; bytes = $_.Length } }
[IO.File]::WriteAllText((Join-Path $bundle 'manifest.json'), ($manifest | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
$zip = $bundle + '.zip'
Compress-Archive -LiteralPath $bundle -DestinationPath $zip -CompressionLevel Optimal
$hash = Get-FileHash -LiteralPath $zip -Algorithm SHA256
[IO.File]::WriteAllText($zip + '.sha256', $hash.Hash + '  ' + [IO.Path]::GetFileName($zip) + [Environment]::NewLine)
Get-Item -LiteralPath $zip | Select-Object FullName, Length
Write-Output ('SHA256: ' + $hash.Hash)
