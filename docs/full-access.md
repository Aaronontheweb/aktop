# Full access

aktop reads the counters your account can see and shows `n/a` for unavailable values. The optional installers set up elevated monitoring as described below. A privileged helper service is the planned long-term fix so the dashboard can run with ordinary user rights.

## Check your access

From an extracted release, run `./aktop --check` on Linux or `./aktop.app/Contents/MacOS/aktop --check` on macOS. Once installed, run `aktop --check`. On Windows, run `.\aktop.exe --check` from PowerShell. For redirected output and a command that waits for the GUI executable to exit, use `Start-Process .\aktop.exe -ArgumentList '--check' -RedirectStandardOutput check.txt -Wait` and read `check.txt`.

The check takes two samples about a second apart and prints a report without opening the dashboard. It reports missing CPU and I/O deltas for processes with a known owner other than yours. When a process starts between samples, its first delta is `n/a`. The report can use the first sample's owner to classify the same process if its second sample shows `n/a`. Processes whose owners are unknown in both samples have their own count. When run through `sudo`, the report still compares against the invoking user so you can compare both runs.

## Linux

A standard user generally cannot read disk I/O for another user's processes. Linux checks both ptrace permissions and the owner-only mode (`0400`) of `/proc/<pid>/io`. `CAP_SYS_PTRACE` satisfies the ptrace check and `CAP_DAC_READ_SEARCH` the file mode, so aktop needs both. Per-process network use is omitted. [Linux I/O access check](https://man7.org/linux/man-pages/man5/proc_pid_io.5.html) · [Linux procfs file modes](https://github.com/torvalds/linux/blob/v6.8/fs/proc/base.c)

Run `sudo ./install.sh` from the extracted release, or `sudo scripts/install.sh` from the source checkout. The script copies the entire folder to `/opt/aktop`, creates `/usr/local/bin/aktop` and adds `/usr/local/share/applications/aktop.desktop` and the launcher icons in `/usr/local/share/icons/hicolor`. It needs `setcap`, supplied by `libcap2-bin` on Debian and Ubuntu.

The installed executable has `cap_dac_read_search,cap_sys_ptrace=ep`, is owned by root and your primary group, and has mode `750`. Those capabilities let the process read any file and inspect any process, which is more than aktop needs, so only you may run that copy: the script refuses to install if anyone else is in your primary group. You already have `sudo`, so this gives you nothing you didn't have; it gives nobody else anything. The installer verifies that the capability is effective and that the native graphics libraries load in secure-execution mode. It stops if that launch or either library fails.

Run `aktop --check` as your desktop user. Expect `Full access: yes (CAP_SYS_PTRACE and CAP_DAC_READ_SEARCH)`, `Secure execution: yes`, and `Native graphics libraries: read`, and a lower `Other-user disk I/O n/a` than before installing. System policy or kernel settings can still leave some counters unavailable.

### Linux secure execution

When Linux confers a file capability on launch, glibc uses secure-execution mode (`AT_SECURE`). It strips loader environment settings such as `LD_LIBRARY_PATH` and `LD_PRELOAD` and restricts `$ORIGIN` expansion. The Linux Native AOT executable has no `$ORIGIN` runpath. In an ordinary launch, it resolves the bundled SkiaSharp and HarfBuzzSharp libraries by absolute path next to the executable. The installer repeats an actual surface and buffer allocation as the invoking user with `AT_SECURE` active. [glibc loader behavior](https://man7.org/linux/man-pages/man8/ld.so.8.html)

The .NET 11 Native AOT runtime's Unix configuration reader uses `getenv`. It has no `AT_SECURE` check there. A standard-user trace of `--check` observed reads for GC options such as `DOTNET_gcServer`, `DOTNET_gcConservative`, `DOTNET_GCHeapHardLimit` and background GC tuning, plus `DOTNET_PROCESSOR_COUNT`, `DOTNET_DbgEnableMiniDump`, `DOTNET_Thread_DefaultStackSize`, the stress-log settings and globalization options. Setting `DOTNET_PROCESSOR_COUNT=2` changed the check's reported core count. CI logs the same kind of override for the installed secure-exec binary. The standard publish links the built-in GC, so standalone GC overrides `DOTNET_GCPath` and `DOTNET_GCName` are inactive. `DOTNET_ROOT` is unnecessary for a self-contained Native AOT executable. Treat the GUI and its startup environment as part of the trusted installation. [Native AOT configuration](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/Runtime/RhConfig.cpp) · [Unix environment lookup](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/Runtime/unix/PalUnix.cpp) · [Native AOT linker defaults](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.Unix.targets)

### Linux by hand and removal

From the extracted archive, copy the folder's contents together. On a new installation, run the following as your desktop user.

```sh
sudo install -d -m 755 /opt/aktop /usr/local/bin /usr/local/share/applications
sudo cp -R . /opt/aktop/
sudo chown -R root:root /opt/aktop
sudo chmod -R a-s,a-t,u=rwX,go=rX /opt/aktop
sudo chown "root:$(id -g)" /opt/aktop/aktop
sudo chmod 750 /opt/aktop/aktop
sudo setcap cap_dac_read_search,cap_sys_ptrace=ep /opt/aktop/aktop
/opt/aktop/aktop --check
```

After the check confirms secure execution and graphics loading, link the command with `sudo ln -sfn /opt/aktop/aktop /usr/local/bin/aktop`. To add the launcher, copy the `[Desktop Entry]` block from `install.sh` to `/usr/local/share/applications/aktop.desktop` as root. Install each `assets/icon/png/aktop-<size>.png` as `<size>x<size>/apps/aktop.png` under `/usr/local/share/icons/hicolor`, and install `assets/icon/aktop.svg` as `scalable/apps/aktop.svg` there. If the check fails, remove the capability with `sudo setcap -r /opt/aktop/aktop` and remove the installation.

To uninstall, use `sudo ./uninstall.sh` from the extracted release or `sudo scripts/uninstall.sh` from the checkout. By hand, remove `/usr/local/bin/aktop`, `/usr/local/share/applications/aktop.desktop`, the aktop icon files under `/usr/local/share/icons/hicolor` and `/opt/aktop` as root. Removing the binary removes its file capability.

## macOS

macOS hides CPU time, memory, thread counts and disk I/O for other users' processes from a standard user. CI observed these as `n/a` for root processes including `launchd`. macOS supplies no disk busy time. APFS volumes on the same physical disk share the disk I/O counters. Per-process network use is omitted.

Run `sudo ./install.sh` from the extracted release, or `sudo scripts/install.sh` from the source checkout. From source, the script publishes aktop and builds the ad-hoc-signed bundle. It installs `/Applications/aktop.app`, clears its quarantine attribute and links `/usr/local/bin/aktop` to the executable inside the bundle. Use a release you trust when clearing quarantine. The script also creates `/usr/local/bin/aktop-admin`, which runs the same executable with elevation.

Run `aktop-admin` from Terminal in your signed-in desktop session. It asks `sudo` for authentication each time and runs the whole GUI as root. `launchctl asuser` selects your GUI session while the process keeps root's credentials. `sudo -H` sets `HOME` to root's home so writes there belong to root. Use `aktop --check` and `aktop-admin --check` to compare the reports. The elevated report should show `Full access: yes (root)` and fewer other-user memory and CPU readings marked `n/a`.

### macOS by hand and removal

From a trusted extracted release, run the following for a new installation.

```sh
sudo install -d -m 755 /Applications /usr/local/bin
sudo ditto aktop.app /Applications/aktop.app
sudo chown -R root:wheel /Applications/aktop.app
sudo chmod -R a-s,a-t,u=rwX,go=rX /Applications/aktop.app
sudo ln -sfn /Applications/aktop.app/Contents/MacOS/aktop /usr/local/bin/aktop
sudo xattr -r /Applications/aktop.app
```

If the last command lists `com.apple.quarantine`, clear it with `sudo xattr -dr com.apple.quarantine /Applications/aktop.app`. Open the bundle in Finder for a standard launch. For an elevated launch from Terminal, run `sudo -k -H /bin/launchctl asuser "$(id -u)" /Applications/aktop.app/Contents/MacOS/aktop`. Append `--check` for the report.

To uninstall, use `sudo ./uninstall.sh` from the extracted release or `sudo scripts/uninstall.sh` from the checkout. By hand, remove `/usr/local/bin/aktop`, `/usr/local/bin/aktop-admin` and `/Applications/aktop.app` as root.

## Windows

Process owners can show `n/a` for system processes, even when their other counters are visible. Windows counts file, device and network traffic in its process I/O counters. It does not expose comparable disk busy time or swap use here. Per-process network use is omitted. Some protected processes can still have unavailable fields when elevated.

Run `.\install.ps1` from the extracted release or `.\scripts\install.ps1` from the source checkout in PowerShell. Installation uses your own account. The script unblocks the installed files in `%LOCALAPPDATA%\Programs\aktop` and adds **aktop** and **aktop (administrator)** to your Start menu. The administrator shortcut requests elevation each launch, so Windows displays a UAC prompt according to your system policy. The whole app runs with the elevated account's rights after approval.

Compare `--check` in regular PowerShell and in PowerShell opened with **Run as administrator**. The elevated report should show `Full access: yes (administrator)`.

### Windows by hand and removal

Copy the entire extracted folder to `%LOCALAPPDATA%\Programs\aktop` and run `Get-ChildItem "$env:LOCALAPPDATA\Programs\aktop" -Recurse -File | Unblock-File` in PowerShell. In your user Start menu Programs folder (`shell:programs` in File Explorer), create two shortcuts to `aktop.exe` named **aktop** and **aktop (administrator)**. In the administrator shortcut's properties, open **Shortcut → Advanced** and select **Run as administrator**.

To uninstall, run `.\uninstall.ps1` from the extracted release or `.\scripts\uninstall.ps1` from the checkout. By hand, delete both shortcuts from `shell:programs` and remove `%LOCALAPPDATA%\Programs\aktop`.

## Installing from source

With the SDK from `global.json` and your OS's Native AOT build prerequisites, the installer publishes for the current supported runtime. It uses the same flags as CI. You can also publish manually from the source checkout and pass that output as `--publish-dir DIRECTORY` on Linux or macOS, or `-PublishDirectory DIRECTORY` on Windows.
