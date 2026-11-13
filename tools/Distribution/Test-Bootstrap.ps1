$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Bootstrap.ps1') -FunctionsOnly
$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot = [IO.Path]::GetFullPath((Join-Path $tempParent ('JwHaptic-detection-' + [guid]::NewGuid().ToString('N'))))
function Assert($Condition, [string]$Label) { if (-not $Condition) { throw $Label }; Write-Output ('PASS ' + $Label) }
function Add-FakeRuntime([string]$Framework, [string]$Version, [string]$File) {
    $path = Join-Path $testRoot ('shared/' + $Framework + '/' + $Version)
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $path $File), 'test marker')
}
try {
    Assert (-not (Test-DesktopRuntime $testRoot)) 'missing runtime detected'
    Add-FakeRuntime 'Microsoft.NETCore.App' '8.0.1' 'coreclr.dll'
    Assert (-not (Test-DesktopRuntime $testRoot)) 'core runtime alone does not satisfy desktop dependency'
    Add-FakeRuntime 'Microsoft.WindowsDesktop.App' '10.0.15' 'PresentationFramework.dll'
    Assert (-not (Test-DesktopRuntime $testRoot)) 'different major version does not satisfy .NET 8'
    Add-FakeRuntime 'Microsoft.WindowsDesktop.App' '8.0.99-preview' 'PresentationFramework.dll'
    Assert (-not (Test-DesktopRuntime $testRoot)) 'preview runtime excluded'
    Add-FakeRuntime 'Microsoft.WindowsDesktop.App' '8.0.1' 'PresentationFramework.dll'
    Assert (Test-DesktopRuntime $testRoot) 'stable x64 core and desktop runtimes accepted'
    Assert (-not (Test-DesktopRuntime $testRoot ([version]'8.0.34'))) 'minimum runtime version respected'
}
finally {
    if (-not $testRoot.StartsWith($tempParent, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected test cleanup target' }
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
