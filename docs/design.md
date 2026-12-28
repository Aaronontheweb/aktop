# Design note

A desktop system monitor for Windows, macOS and Linux. It runs Akka.NET 1.6 actors inside an Avalonia app: one process, no cluster, no database, no config. It is a teaching sample, so when two designs work, we take the one that is easier to read.

## The rule for what becomes an actor

**One actor per source that can be polled, and can fail, on its own.**

If one OS call returns every item, that is one actor and the items are rows in its message. If each item needs its own call, and that call can fail while the others work, each item gets an actor.

| Source | Actors | Why |
|---|---|---|
| CPU | 1 | One call returns every core. Per-core actors would split one reading into N messages. |
| CPU clock, load average, temperatures | 1 each | They use independent OS calls and can fail separately. |
| Battery | 1 | Power status can be read and can fail on its own. |
| Memory | 1 | One call. |
| Network | 1 | One call returns the table of interfaces. |
| Disks | 1 scanner, 1 per volume | Each volume is queried by itself. A stuck or ejected drive should hold up only its own actor. |
| Processes | 1 scanner, 1 per process | Each process is read by itself. It can exit or refuse access while the rest are fine, and it has a lifetime of its own. |
| Platform info | 0 | Read once at startup. A plain record will do. |

So a CPU core or a network interface does not get an actor of its own.

## The tree

```mermaid
flowchart TD
  user["/user"] --> samplers
  user --> dashboard
  samplers --> cpu
  samplers --> clock["CPU clock"]
  samplers --> load["load average"]
  samplers --> temperature["CPU temperatures"]
  samplers --> battery
  samplers --> memory
  samplers --> network
  samplers --> disks
  samplers --> processes
  disks --> disk["one per volume"]
  processes --> process["one per process"]
  samplers -. readings .-> dashboard
  dashboard -- frame --> ui["Avalonia window"]
  ui -- ack --> dashboard
```

- **Samplers** (`cpu`, `memory`, `network`, each volume, each process) own a timer and the last raw counters. On each tick they read, work out the rate since the last read, and tell the dashboard.
- **Scanners** (`disks`, `processes`) list what exists and start an actor for anything that has none. They never stop a child.
- **A process actor stops itself** when its process is gone, or when the PID now belongs to a process with a different start time. The next scan starts a new actor. Volumes work the same way.
- **The dashboard** keeps the latest readings and the graph history. It watches each process actor, so a row leaves the table when its actor terminates. No separate "process exited" message is needed.

The process table's **Tree** view groups processes by parent PID. A launcher is a process whose job includes starting other programs, such as `systemd`, `gnome-shell`, `launchd`, or `explorer.exe`. Its direct children appear as top-level rows so you can find your apps without opening layers of system and desktop processes. An app still groups its own workers, and launcher totals exclude promoted rows. Hover over a promoted program's name to see its real parent's name and PID.

## Who owns the timers

Each actor owns its own, through `IWithTimers`. There is no central clock.

| Actor | Its timer drives | Proposed interval |
|---|---|---|
| CPU, CPU clock, load average, temperatures, memory, network | its own read | 1 s |
| Battery | its own read | 10 s with a battery or unavailable data, 60 s after an absent reading |
| Each volume | its own read | 2 s |
| Each process | its own read | 2 s, first tick at a random offset |
| Disk scanner | listing volumes | 5 s |
| Process scanner | listing PIDs | 2 s |
| Dashboard | sending a frame if something changed | 1 s |

- A slow or stuck read delays only its own actor. A central clock would keep queueing ticks behind it.
- Akka ties a timer to the actor's life. It is cancelled when the actor stops or restarts, and `PreStart` starts it again.
- The random offset spreads the process reads out, so they do not all land on the same moment.
- The header offers 500 ms, 1 s, 2 s and 5 s. The selection scales the polling intervals in the table. Samplers restart their own timers on receipt of the change, and scanners pass it to current and future children.
- The scheduler checks for due timers every 100 ms. Grouping nearby deadlines reduces thread-pool wakeups while keeping the process reads spread across the poll interval.
- Samplers and the dashboard run at separate rates. Reading faster does not redraw faster.
- The dashboard keeps sixty seconds of history by timestamp. The header clock updates on the UI thread once a second.

The cost is one timer per process, which is small. In a throwaway AOT test, 2,000 actors that each ticked once a second used about 4% of one core.

## Failure

| What happened | Response |
|---|---|
| Access denied, or the platform has no such metric | A value, not an exception. The UI shows "n/a". |
| The process or volume is gone | The actor stops itself. |
| Anything unexpected | Throw. The parent restarts the actor and logs it. |

Access denied and a vanished process are not restart cases, because a restart fixes neither. The actor would fail again on every tick, and a normal desktop has many processes the user may not read.

A restarted sampler loses its last counters, so its next reading is a new baseline and the rate skips one tick. The history lives in the dashboard, so the graphs survive. Restarts need no backoff: the poll interval already spaces them out.

## Getting to the screen

The dashboard ticks once a second, at the rate of the fastest samplers. If something changed, it builds one immutable frame from the readings received so far and posts it to the UI thread. The UI replies when the frame is applied, and the dashboard sends no other until then. A slow UI gets fewer frames, and no actor ever waits for it. The window redraws a graph when its history changes.

The dashboard switches behaviour with `Become`, because what it does with a message depends on where it is:

| Behaviour | Draw tick | Ack | Window minimized | Window restored |
|---|---|---|---|---|
| Waiting for window | ignore | ignore | ignore | ignore |
| ReadyToDraw | send a frame if anything changed, then await its ack | ignore (stale) | stop the draw timer, go hidden | ignore |
| AwaitingFrameApplied | ignore | the matching ack returns to ReadyToDraw | stop the draw timer, go hidden | ignore |
| Hidden | none: the timer is stopped | ignore | ignore | redraw now, restart the timer |

Every behaviour records readings and stopped samplers, so history keeps growing while the window is busy or minimized. A `WindowReady` from a restarted window actor returns to ReadyToDraw when visible, since the frame it was applying is lost.

Each behaviour is one exhaustive switch over the closed `DashboardMessage` hierarchy, so a new message fails the build until every behaviour handles it. The state itself (latest readings, history, frame numbers) lives in `DashboardState`, an immutable record the actor replaces on each change. Tests drive it with plain timestamps, without an actor system.

## What the window shows

The computer: platform (OS and version, architecture, CPU model and core counts), uptime, battery when present, CPU, memory, network, disks and processes. One footer line covers the app itself: AOT or JIT build, startup time and memory use.

| Area | Shown |
|---|---|
| CPU | total and per-core 60-second history, user and system split, clock speed, load average and temperatures |
| Memory | history, used, available, cached and free as shares of total RAM, and a separate swap bar |
| Network | bytes in and out per interface, errors, drops, total excluding loopback, history |
| Disks | space used, read and write rate, busy percent, aggregate traffic history |
| Each process | name, PID, owner, CPU and its last 30 samples, memory, I/O, threads |

Per-process network use is left out: we found no documented way to read it without extra rights on any of the three. The limits below decide what shows "n/a". Each OS's platform reader also lists them in plain words (`PlatformInfo.Limits`), and the CPU model line has an information tooltip with that list. A limit is fixed for the OS, so it is stated once there rather than tagged on every reading.

The actors stay behind the scenes. The window has no actor count, message rate or restart log. Supervision is shown in the code and proved in the tests.

## Platform layer

One small reader interface per source, with Linux, Windows and macOS versions picked once at startup. Native calls use `LibraryImport` and blittable structs, which work under Native AOT. No WMI and no `PerformanceCounter`. Each OS builds its own binary in CI, because Native AOT does not cross-compile between operating systems.

The actor table holds on all three, going by the docs. None of these calls has been run on Windows or macOS yet.

| Source | Linux | Windows | macOS |
|---|---|---|---|
| CPU | `/proc/stat` | `NtQuerySystemInformationEx`, once per processor group | `host_processor_info` |
| CPU shape | sysfs topology and hybrid CPU masks, then `/proc/cpuinfo` | `GetLogicalProcessorInformationEx` | `hw.physicalcpu` and performance-level sysctls |
| Battery | sysfs `power_supply` | `GetSystemPowerStatus` | IOKit power sources |
| CPU clock | `scaling_cur_freq`, then `/proc/cpuinfo` | `CallNtPowerInformation` | `hw.cpufrequency` on Intel |
| Load average | `getloadavg` | unavailable | `getloadavg` |
| CPU temperatures | `hwmon` | unavailable | unavailable |
| Memory | `/proc/meminfo` | `GlobalMemoryStatusEx`, `GetPerformanceInfo`, PDH free pages counter | `host_statistics64`, `sysctl` |
| Network | `/proc/net/dev` | `GetIfTable2` | `sysctl NET_RT_IFLIST2` |
| Volume space | `statvfs` | `GetDiskFreeSpaceEx` | `statfs` |
| Disk I/O | `/sys/class/block/<dev>/stat` | `IOCTL_DISK_PERFORMANCE` | IOKit |
| PID list | `/proc` | `NtQuerySystemInformation` | `proc_listallpids` |
| One process | `/proc/<pid>/stat` | `GetProcessTimes`, `GetProcessMemoryInfo` | `proc_pidinfo` |
| Its disk I/O | `/proc/<pid>/io` | `GetProcessIoCounters` | `proc_pid_rusage` |

What a normal user will not see, or will see differently:

- **macOS:** CPU and memory for other users' processes are denied. Disk busy percent is not offered.
- **Linux:** disk I/O is denied for other users' processes.
- **Windows:** per-process I/O counts all I/O, not only disk, so the column needs a different label there.

Traps to cover:

- Windows returns only one processor group (64 cores at most) unless asked for each.
- macOS process CPU time is in Mach ticks, not nanoseconds. On Apple silicon that is off by about 42 times if missed, and the usual conversion call is wrong under Rosetta.

Space belongs to a volume, but macOS counts I/O per physical disk. We keep one actor per volume. Linux and Windows can report I/O for the volume itself; on macOS the volume shows the I/O of the disk behind it.

## Tests

Akka.Hosting.TestKit with fake readers, so every test runs on any OS: a sampler that throws is restarted and reports again; a process that exits stops its actor and its row goes away; a reused PID gets a new actor; access denied reports "n/a" without a restart; no second frame is sent before the UI replies.
