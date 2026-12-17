param([string] $PublishDirectory)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This installer is for Windows.' }

$programs = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs'
$destination = Join-Path $programs 'aktop'
$startMenu = [Environment]::GetFolderPath('Programs')
$build = $null
$stage = $null
$backup = $null

try {
    if ($PublishDirectory) {
        $payload = (Resolve-Path -LiteralPath $PublishDirectory).ProviderPath
    } elseif (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'aktop.exe') -PathType Leaf) {
        $payload = $PSScriptRoot
    } else {
        $repo = Split-Path -Parent $PSScriptRoot
        if (-not (Test-Path -LiteralPath (Join-Path $repo 'src/Aktop/Aktop.csproj'))) {
            throw 'No release binary or source checkout found.'
        }
        if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne 'X64') {
            throw 'Native AOT publishing on Windows requires an x64 host.'
        }
        $build = Join-Path ([IO.Path]::GetTempPath()) ("aktop-publish-$([guid]::NewGuid())")
        $payload = Join-Path $build 'out'
        Push-Location -LiteralPath $repo
        try {
            dotnet publish src/Aktop/Aktop.csproj -c Release -r win-x64 `
                -p:PublishAot=true -p:TrimmerSingleWarn=false -o $payload
            if ($LASTEXITCODE -ne 0) { throw "Native AOT publish failed (exit $LASTEXITCODE)." }
        } finally {
            Pop-Location
        }
        Get-ChildItem -LiteralPath $payload -Recurse -File |
            Where-Object { $_.Extension -in '.pdb', '.dbg' } | Remove-Item -Force
    }

    if (-not (Test-Path -LiteralPath (Join-Path $payload 'aktop.exe') -PathType Leaf)) {
        throw "No aktop.exe in $payload."
    }

    $stage = Join-Path $programs ("aktop-install-$([guid]::NewGuid())")
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    Get-ChildItem -LiteralPath $payload -Force | Copy-Item -Destination $stage -Recurse -Force
    Get-ChildItem -LiteralPath $stage -Force -Recurse -File | Unblock-File
    if (Test-Path -LiteralPath $destination) {
        if (-not (Test-Path -LiteralPath (Join-Path $destination 'aktop.exe') -PathType Leaf)) {
            throw "$destination is not an aktop installation."
        }
        $backup = Join-Path $programs ("aktop-backup-$([guid]::NewGuid())")
        Move-Item -LiteralPath $destination -Destination $backup
    }
    Move-Item -LiteralPath $stage -Destination $destination
    $stage = $null

    New-Item -ItemType Directory -Path $startMenu -Force | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $exe = Join-Path $destination 'aktop.exe'
    foreach ($name in 'aktop', 'aktop (administrator)') {
        $path = Join-Path $startMenu "$name.lnk"
        $shortcut = $shell.CreateShortcut($path)
        $shortcut.TargetPath = $exe
        $shortcut.WorkingDirectory = $destination
        $shortcut.Save()

        # LinkFlags starts at offset 0x14. RunAsUser is bit 13 (0x20 in byte 0x15).
        $bytes = [IO.File]::ReadAllBytes($path)
        $bytes[0x15] = $bytes[0x15] -band 0xDF
        if ($name -eq 'aktop (administrator)') { $bytes[0x15] = $bytes[0x15] -bor 0x20 }
        [IO.File]::WriteAllBytes($path, $bytes)
    }

    Write-Output "Installed and unblocked aktop in $destination."
    Write-Output "Added 'aktop' and 'aktop (administrator)' to $startMenu."
} finally {
    if ($backup -and (Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $destination)) {
        Move-Item -LiteralPath $backup -Destination $destination
    }
    foreach ($directory in $stage, $build, $backup) {
        if ($directory -and (Test-Path -LiteralPath $directory)) {
            Remove-Item -LiteralPath $directory -Recurse -Force
        }
    }
}
