# aktop

A desktop system monitor for Windows, macOS and Linux, built with Avalonia and Akka.NET 1.6 (currently a prerelease). It was inspired by terminal monitors like btop.

<!-- Demo GIF goes here once it exists:
![aktop running](docs/aktop.gif)
-->

*A demo GIF is coming in [#21](https://github.com/Aaronontheweb/aktop/issues/21).*

aktop is a showcase for one idea: Akka.NET is a toolkit, not a framework. You can run actors inside a desktop app, in one process, with no cluster, no database and no infrastructure. Clone it, run it, and read the code.

## Run it

```shell
git clone https://github.com/Aaronontheweb/aktop.git && cd aktop && dotnet run --project src/Aktop
```

You need the .NET SDK version in [`global.json`](global.json). aktop needs no admin rights and no config.

To build the Native AOT version for this machine and start it:

```shell
dotnet publish src/Aktop -c Release --ucr -p:PublishAot=true -o artifacts/aot && artifacts/aot/aktop
```

On Windows PowerShell:

```powershell
dotnet publish src/Aktop -c Release --ucr -p:PublishAot=true -o artifacts/aot; if ($LASTEXITCODE -eq 0) { .\artifacts\aot\aktop.exe }
```

The first build takes about a minute; after that, run `artifacts/aot/aktop` directly. Native AOT also needs a C toolchain: `clang` and `zlib1g-dev` on Linux, the Xcode command line tools on macOS, or Visual Studio's "Desktop development with C++" workload on Windows ([prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites)).

## Download a release

Choose the archive for your platform from [GitHub Releases](https://github.com/Aaronontheweb/aktop/releases). On Windows, extract the `win-x64` zip and run `aktop.exe`. On Linux, extract the `linux-x64` tarball and run `./aktop`.

On macOS 15 or later, download the `osx-arm64` zip for Apple silicon or the `osx-x64` zip for an Intel Mac. Extract it and open `aktop.app` in Finder. The app is ad-hoc signed. If macOS blocks a quarantined download and you trust the release, run `xattr -dr com.apple.quarantine aktop.app` from the extracted folder, then open the app. To install it in Applications with Terminal commands, follow the [full-access guide](docs/full-access.md).

## See everything (optional)

Run `aktop --check` to see which sources aktop can read and which process counters show `n/a`. See the [full-access guide](docs/full-access.md) for the installers, the permissions each OS needs, and how to remove them.

## Logging

aktop prints nothing to the console. To see Akka.NET's log while you investigate a problem, set `AKTOP_LOG` to `debug`, `info`, `warning` or `error` before you start it:

```bash
AKTOP_LOG=info dotnet run --project src/Aktop
```

On Windows PowerShell, use `$env:AKTOP_LOG = "info"` first. Any other value, or none, leaves logging off.

## Native AOT

aktop publishes as a native executable with its companion libraries in one folder:

```shell
dotnet publish src/Aktop -c Release -r <rid> -p:PublishAot=true
```

Use one of these runtime identifiers (`<rid>`):

- `win-x64`
- `linux-x64`
- `osx-arm64`
- `osx-x64`

Native AOT does not cross-compile between operating systems, so build each binary on the OS it targets. CI publishes all four on every pull request, on a runner for that OS, and checks that each binary starts.

To build and open the bundle from a macOS checkout, use `osx-arm64` or `osx-x64` for your Mac.

```shell
dotnet publish src/Aktop -c Release -r <rid> -p:PublishAot=true -o out/publish
scripts/make-app-bundle.sh out/publish out 0.1.0
open out/aktop.app
```

Regenerate the platform icons after editing the artwork in `assets/icon/` by running `scripts/build-icons.py` with `rsvg-convert` and Python Pillow installed.

## Native AOT vs JIT

Run this from the repo on a quiet desktop with PowerShell 7, the .NET SDK from `global.json`, and the Native AOT toolchain listed above.

```shell
pwsh scripts/measure-startup.ps1
```

The script publishes three builds for the host architecture. The framework-dependent JIT build uses the installed .NET runtime. The self-contained JIT build ships the runtime without trimming. Native AOT uses the same publish settings as CI. The script rotates the build order over seven runs per build. Use `-Runs` to change the sample count. Leave the window visible and avoid interacting with it during the run. Linux uses the current `DISPLAY`. CI runs Linux under Xvfb and uploads one table per target. CI runners are shared machines, so expect timing and memory to vary with host load, graphics backend, and the processes the dashboard monitors.

- **Publish** is the uncompressed folder size after debug symbols are removed.
- **Without native graphics libraries** subtracts Skia, HarfBuzz, Avalonia Native, and ANGLE. The self-contained build still counts the .NET runtime and its native files.
- **First data frame** is the median time from OS process start through the Avalonia compositor drawing a dashboard frame with live data.
- **Working set at first frame** and **working set at 30 s** are median resident process memory at those points. The 30-second interval starts at process launch.

The script saves the table at `artifacts/measure/<rid>/<run>/results.md`.

Measured in December 2026. `linux-x64` ran on a quiet KVM VM (8 vCPUs, software rendering, Xvfb) watching about 340 processes. The other targets ran on GitHub's shared runners. "First data frame" includes waiting for the CPU sampler's second reading, so about 2 s is the floor for every build. The window itself appears in about 0.3 s.

| Target | Build | Publish (MiB) | Without native graphics libraries (MiB) | First data frame (ms) | Working set at first frame (MiB) | Working set at 30 s (MiB) |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| linux-x64 | JIT, framework-dependent | 29.4 | 16.1 | 3,446 | 211 | 237 |
| linux-x64 | JIT, self-contained | 109.7 | 96.3 | 3,466 | 212 | 238 |
| linux-x64 | Native AOT | 39.1 | 25.8 | 2,263 | 151 | 165 |
| win-x64 | JIT, framework-dependent | 35.1 | 17.2 | 3,757 | 155 | 197 |
| win-x64 | JIT, self-contained | 118.2 | 100.2 | 3,833 | 156 | 198 |
| win-x64 | Native AOT | 43.0 | 25.0 | 2,282 | 96 | 141 |
| osx-arm64 | JIT, framework-dependent | 35.4 | 16.1 | 3,063 | 193 | 222 |
| osx-arm64 | JIT, self-contained | 120.9 | 101.6 | 3,458 | 194 | 222 |
| osx-arm64 | Native AOT | 40.2 | 20.9 | 2,932 | 127 | 139 |
| osx-x64 | JIT, framework-dependent | 35.4 | 16.1 | 3,651 | 118 | 136 |
| osx-x64 | JIT, self-contained | 114.7 | 95.4 | 4,326 | 118 | 137 |
| osx-x64 | Native AOT | 41.6 | 22.3 | 2,118 | 73 | 90 |

## How the actors are organized

```mermaid
flowchart TD
  user["/user"] --> samplers
  user --> dashboard
  samplers --> cpu
  samplers --> memory
  samplers --> network
  samplers --> disks
  samplers --> processes
  disks --> disk["one per volume"]
  processes --> process["one per process"]
  samplers -. readings .-> dashboard
  dashboard -- frame --> window["window actor"]
  window -- ack --> dashboard
  window --> ui["Avalonia window"]
```

**The rule:** one actor per source that can be polled, and can fail, on its own.

If one OS call returns every item, that is one actor, and the items are rows in its message. CPU is one actor for all cores, and network is one actor for all interfaces. If each item needs its own call, and that call can fail while the others work, each item gets an actor. That is why each volume and each process has one. The disk and process scanners list what exists and start an actor for anything new.

**Timers.** Each actor owns its timer, through `IWithTimers`. There is no central clock, so a slow read delays only the actor that made it. CPU, memory and network poll every second. Volumes and processes poll every two seconds. The dashboard has its own 100 ms timer for frames.

**Failure.** A reader that can't see a value, because access is denied or the OS has no such metric, returns null, and the window shows "n/a". When a process or volume is gone, its actor stops itself, and the dashboard drops its row because it watches the actor. If anything else throws, the parent restarts the actor under Akka's default strategy. A restarted sampler loses its last counters, so its rate skips one tick. The graph history lives in the dashboard and survives.

**Getting to the screen.** The dashboard builds one immutable frame when something has changed. It sends the frame to a window actor that runs on Akka's synchronized dispatcher, which runs it on the Avalonia UI thread. That actor updates the window and replies with an ack. The dashboard sends no other frame until the ack arrives, so a slow UI gets fewer frames and no actor waits for it.

The [design note](docs/design.md) covers the rest: intervals, the platform layer, and the tests.

## Status

The actors, window, and native readers work on all three systems. Counters that the OS does not provide to the current account show `n/a`.

| | Linux | Windows | macOS |
|---|---|---|---|
| Actors, window, tests | Works | Works | Works |
| Native AOT build in CI | Works | Works | Works |
| Readers for CPU, memory, network, disks and processes | Works | Works | Works |

The path to the first release is in the [roadmap, #22](https://github.com/Aaronontheweb/aktop/issues/22).

## License

Apache 2.0. Copyright 2026 [Aaron Stannard](https://aaronstannard.com/). See [`LICENSE`](LICENSE) and [`NOTICE`](NOTICE).
