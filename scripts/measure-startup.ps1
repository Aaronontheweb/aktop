#Requires -Version 7.0
param([ValidateRange(1, 2147483647)][int] $Runs = 7)

$ErrorActionPreference = 'Stop'

if ($IsLinux -and [string]::IsNullOrWhiteSpace($env:DISPLAY)) {
    throw 'No DISPLAY. Run in an X11 session or use xvfb-run -a pwsh scripts/measure-startup.ps1.'
}

$os = if ($IsWindows) { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
$arch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$rid = "$os-$arch"
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/Aktop/Aktop.csproj'
$output = Join-Path $repo "artifacts/measure/$rid/$([guid]::NewGuid().ToString('N'))"
$executable = $IsWindows ? 'aktop.exe' : 'aktop'

# Exclude the native graphics libraries shipped by Avalonia and its dependencies.
# The .NET runtime and its native components still count toward the self-contained build.
$graphicsLibrary = '^(lib(SkiaSharp|HarfBuzzSharp|AvaloniaNative)\.(dll|dylib|so)|av_lib(glesv2|egl)\.dll)$'
$builds = @(
    @{ Id = 'jit-framework'; Name = 'JIT, framework-dependent'; Options = @('--self-contained', 'false', '-p:PublishTrimmed=false') }
    @{ Id = 'jit-self-contained'; Name = 'JIT, self-contained'; Options = @('--self-contained', 'true', '-p:PublishTrimmed=false') }
    @{ Id = 'aot'; Name = 'Native AOT'; Options = @('-p:PublishAot=true', '-p:TrimmerSingleWarn=false') }
)

function Measure-Launch($exe, $probePath) {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = Split-Path -Parent $exe
    $start.UseShellExecute = $false
    $start.Environment['AKTOP_STARTUP_PROBE'] = $probePath
    $app = [Diagnostics.Process]::Start($start)
    try {
        $sampleAt = $app.StartTime.ToUniversalTime().AddSeconds(30)
        while (!(Test-Path -LiteralPath $probePath -PathType Leaf)) {
            if ($app.WaitForExit(50)) {
                throw "$exe exited before writing the startup probe (exit $($app.ExitCode))."
            }
            if ([datetime]::UtcNow -ge $sampleAt) {
                throw "$exe did not write the startup probe within 30 seconds."
            }
        }

        $probe = Get-Content -LiteralPath $probePath -Raw | ConvertFrom-Json
        $remaining = [Math]::Max(0, [Math]::Ceiling(($sampleAt - [datetime]::UtcNow).TotalMilliseconds))
        if ($app.WaitForExit([int]$remaining)) {
            throw "$exe exited before the 30-second sample (exit $($app.ExitCode))."
        }
        $app.Refresh()
        $workingSet = $app.WorkingSet64

        if ($IsWindows) {
            if (!$app.CloseMainWindow()) { throw "Could not close the window for $exe." }
        } else {
            & kill -TERM $app.Id
            if ($LASTEXITCODE -ne 0) { throw "Could not send SIGTERM to $exe." }
        }
        if (!$app.WaitForExit(10000)) { throw "$exe did not shut down within 10 seconds." }
        if ($app.ExitCode -ne 0) { throw "$exe shut down with exit $($app.ExitCode)." }

        @{ FirstFrameMs = $probe.elapsedMilliseconds; FirstFrameBytes = $probe.workingSetBytes; SteadyBytes = $workingSet }
    } finally {
        try {
            if (!$app.HasExited) {
                $app.Kill()
                $app.WaitForExit(10000) | Out-Null
            }
        } finally {
            $app.Dispose()
        }
    }
}

function Get-Median([double[]] $values) {
    [Array]::Sort($values)
    $middle = [int][Math]::Floor($values.Length / 2)
    if ($values.Length % 2) { return $values[$middle] }
    ($values[$middle - 1] + $values[$middle]) / 2
}

Push-Location $repo
try {
    foreach ($build in $builds) {
        $directory = Join-Path $output $build.Id
        $options = $build.Options
        & dotnet publish $project -c Release -r $rid -o $directory @options
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $($build.Name)." }

        Get-ChildItem -LiteralPath $directory -Force -Recurse -Directory -Filter '*.dSYM' |
            Remove-Item -Recurse -Force
        Get-ChildItem -LiteralPath $directory -Force -Recurse -File |
            Where-Object Extension -In '.pdb', '.dbg', '.dSYM' | Remove-Item -Force
        $files = Get-ChildItem -LiteralPath $directory -Force -Recurse -File
        $build.Size = ($files | Measure-Object Length -Sum).Sum
        $build.SizeWithoutGraphics = ($files | Where-Object Name -NotMatch $graphicsLibrary | Measure-Object Length -Sum).Sum
        $build.Exe = Join-Path $directory $executable
        $build.Samples = [Collections.Generic.List[hashtable]]::new()
    }
} finally {
    Pop-Location
}

# Rotate the starting build in each round so every build gets each position.
for ($round = 0; $round -lt $Runs; $round++) {
    for ($position = 0; $position -lt $builds.Count; $position++) {
        $build = $builds[($round + $position) % $builds.Count]
        Write-Host "Run $($round + 1)/$Runs - $($build.Name)"
        $path = Join-Path $output "$($build.Id)-$($round + 1).json"
        $build.Samples.Add((Measure-Launch $build.Exe $path))
    }
}

$table = @(
    "### $rid ($Runs runs per build)"
    ''
    '| Build | Publish (MiB) | Without native graphics libraries (MiB) | First data frame (ms) | Working set at first frame (MiB) | Working set at 30 s (MiB) |'
    '| --- | ---: | ---: | ---: | ---: | ---: |'
    foreach ($build in $builds) {
        [string]::Format([Globalization.CultureInfo]::InvariantCulture,
            '| {0} | {1:F2} | {2:F2} | {3:F1} | {4:F2} | {5:F2} |',
            $build.Name, ($build.Size / 1MB), ($build.SizeWithoutGraphics / 1MB),
            (Get-Median $build.Samples.FirstFrameMs), ((Get-Median $build.Samples.FirstFrameBytes) / 1MB),
            ((Get-Median $build.Samples.SteadyBytes) / 1MB))
    }
)
$report = Join-Path $output 'results.md'
$table | Set-Content -LiteralPath $report
$table | Write-Output
Write-Host "Saved $report"
if ($env:GITHUB_STEP_SUMMARY) { $table + '' | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY }
