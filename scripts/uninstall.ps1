$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This uninstaller is for Windows.' }

$destination = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs/aktop'
$startMenu = [Environment]::GetFolderPath('Programs')
foreach ($name in 'aktop', 'aktop (administrator)') {
    $path = Join-Path $startMenu "$name.lnk"
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
}
if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
Write-Output "Removed $destination and both aktop Start menu shortcuts."
