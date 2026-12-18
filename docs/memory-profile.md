# Memory profiling for issue #33

On this VM the Native AOT dashboard went from **196.9 to 169.1 MiB RSS** at 60 seconds with the real readers and five processes. The GC reported **38.2 to 22.6 MiB committed** at its latest collection. The largest change came from replacing the header's circled information glyph with a drawn icon. With 500 synthetic processes, RSS went from **198.7 to 176.0 MiB** and the JIT heap dump went from **22.24 to 10.78 MiB**.

## Where the memory goes

Baseline `009a96c` on Linux x64 with .NET SDK 11.0.101, eight logical CPUs, 16 MiB of L3 and Xvfb at 1360×900×24 and 96 DPI. The desktop runs used Mesa's software GL environment. RSS counts each mapped resident page in full. PSS divides shared pages among the processes mapping them. Private is `Private_Clean + Private_Dirty` from `smaps_rollup`. Shared libraries and concurrent runs on the machine can move the private and PSS figures independently of RSS.

| Fixed cost | Measured memory | Where it came from |
| --- | ---: | --- |
| Runtime probe, no host or window | 27.2 MiB RSS | 9.7 MiB private at 35 s. The managed estimate was 0.57 MiB and no GC had reported a commit sample. The probe includes its timer and logging. |
| Akka host and machine samplers, zero watched processes | 52.5 MiB RSS | 25.3 MiB above the runtime probe at the endpoints. This includes the host, machine readers, loaded code and GC growth. The zero-process JIT dump counted 93 KiB of objects whose types came from Akka assemblies. |
| Avalonia, Fluent and Skia, blank native window | 138.2 MiB RSS | 111.0 MiB above the runtime probe. Skia and HarfBuzz library mappings in the full baseline window were 3.74 and 1.43 MiB RSS. Types from Avalonia assemblies in the zero-process JIT dashboard dump totaled 3.88 MiB. |
| X11 graphics initialization | 65.5 MiB RSS | LLVM and Gallium mappings alone, including 7.8 MiB private dirty and 25.4 MiB PSS in the full baseline. Explicitly selecting Avalonia's software backend avoided these mappings. |
| X11 pixel buffer | 4.67 MiB resident | A 4,784 KiB anonymous mapping in the full retained run, matching the 1360×900 32-bit surface rounded to pages. A same-sized mapping was also present in the non-retained sample. The toggle comparison below measures the cost of keeping and reusing the buffer. |
| Font fallback for the information icon | 11.1 MiB RSS + 10.15 MiB of managed objects | WenQuanYi Zen Hei file mapping and one 10,641,056-byte `glyf` table array. SOS traced the array through `GlyphTypeface` and a text layout whose source was U+24D8. |
| GC memory in the full real baseline | 21.8 MiB heap, 38.2 MiB committed | `GC.GetGCMemoryInfo()` at 60 s. These are figures from the last collection. The 16.4 MiB gap includes allocation space and fragmentation, with residency counted separately by Linux. |

The rows use different measurements and overlap. For a partition of the whole real baseline at 60 s, `/proc/self/status` showed **117.6 MiB file RSS and 79.3 MiB anonymous RSS**. `smaps_rollup` showed 92.0 MiB private. The app executable alone mapped 23.2 MiB resident, with the runtime, app, Akka and Avalonia code linked into that image.

## Watching more processes

The harness swaps in `FakeReaders` for process enumeration and sampling. It drives the normal scanner, per-process timers, dashboard actor, frame acknowledgments and Avalonia window. CPU and I/O counters advance and each fake PID has a stable name, parent and command line. The other readers stay live. Eighty seconds gives the active actors time to fill their 30-sample histories.

| Fake processes | AOT RSS before → after | Heap at last GC before → after | Committed at last GC before → after | App CPU before → after |
| ---: | ---: | ---: | ---: | ---: |
| 500 | 198.7 → 176.0 MiB | 26.1 → 14.1 MiB | 39.8 → 28.7 MiB | 4.47% → 5.17% |
| 1,000 | 197.0 → 179.5 MiB | 28.8 → 23.4 MiB | 38.1 → 32.7 MiB | 7.30% → 3.17% |
| 2,000 | 219.4 → 191.1 MiB | 47.7 → 33.7 MiB | 59.9 → 44.2 MiB | 8.27% → 6.23% |

These are endpoint memory samples and CPU over the last 30 seconds as a percent of one core. RSS can fall between runs with more rows because GC commit and collection timing vary. The 500-process actor-only run grew **52.5 to 58.6 MiB RSS** from the zero-process host run, including about **4.0 MiB** more heap at the latest collection. The full JIT dump grew **4.20 MiB** from 0 to 500 rows after a collection. A shallow breakdown of that 500-process dump follows. Object counts include snapshots still in use.

| Per-process area | Measured at 500 processes | Notes |
| --- | ---: | --- |
| Process actors and Akka plumbing | 1,110,360 additional bytes, about 2.17 KiB per process | Akka assembly objects, mailbox slot objects and process samplers, minus the same groups in the zero-process dump. |
| Raw counters and reported readings | 162,336 bytes | 500 `ProcessCounters` plus 568 `ProcessUsage` records. |
| CPU histories | 1,008,536 bytes | 15,545 immutable list nodes and 569 list wrappers, before counting the history dictionary. |
| Table models and bindings | 76,360 bytes in slots and branches, 18,864 bytes in typed bindings for those models | 500 slots, nine realized branches. The typed bindings are one part of a realized cell. |
| Command lines | 112,000 bytes, 224 B per string | Measured thread allocation with and without the 101-character fake command line, excluding the extra fake reader counters record. The sampler, readings and table share the string. Real command lines vary in length. |

## Changes and measured effects

| Change | Measured effect |
| --- | --- |
| Draw the header information icon and tree disclosure arrows as paths | The JIT heap lost the 10.15 MiB glyph table and the full AOT default view lost the 11.1 MiB font file mapping. In a separate tree-view run, drawing the disclosure removed a 744 KiB DejaVu Sans mapping. The tooltip, click target and disclosure labels are preserved. |
| Store each 30-sample process sparkline as an immutable array of nullable CPU values | With histories full, an isolated run through `DashboardState.Record` allocated 1,480 → 1,320 B per reading at 500 PIDs. In the history-only AOT run at 500, RSS moved 198.7 → 195.7 MiB and GC commit 39.8 → 35.8 MiB, with CPU 4.47% → 4.93% on the shared VM. Sparklines use sample positions and still show missing samples as gaps. The 60-second machine histories still use timestamps. |
| Notify only the sparkline when the displayed row and branch state match | With 500 stable rows on JIT, the table's own `Apply` allocated 2.46 → 1.06 KiB per frame over 25 frames after startup. This comparison toggled only the notification sent by the slot. The full-window allocation rate varied between runs. |

The dashboard was already sharing immutable collections across frames. At the default 1 Hz frame rate there is no per-frame deep copy of every row. Most dashboard state allocation comes from replacing data as samplers report. At 500 fake processes the baseline window's `Apply` allocated **253 KiB per frame** on the UI thread and the process allocated **2.95 MiB/s** across all threads over the last 30 seconds. `Apply` excludes later layout and rendering work. The 500-row JIT counters gave **3.01 → 3.02 MiB/s** and **39.4 → 24.6 MiB committed** over their 35-second windows. Lower retained memory explains the commit reduction better than the small change in overall allocation rate.

## GC and renderer trials

| AOT trial | RSS | Committed at last GC | App CPU | Observed trade-off |
| --- | ---: | ---: | ---: | --- |
| Real baseline | 197.0 MiB | 38.2 MiB | 3.60% | 9 gen0 collections and 93 ms of GC pause time in the last 30 s. |
| `DOTNET_GCGen0MaxBudget=200000` (hex, 2 MiB) | 189.2 MiB | 30.2 MiB | 4.17% | 39 gen0 collections and 242 ms of GC pause time. At 500 rows it saved 2.4 MiB RSS and increased gen0 collections from 12 to 48 per 30 s. |
| `DOTNET_GCConserveMemory=5` | 192.2 MiB | 33.8 MiB | 2.67% | Nine gen0 collections and 67 ms of GC pause time. |
| `DOTNET_gcConcurrent=0` | 198.2 MiB | 40.0 MiB | 3.93% | Nine gen0 collections and 112 ms of GC pause time. |
| Retained vs non-retained X11 path, 500 fake rows | 198.7 → 203.4 MiB | 39.8 → 35.5 MiB | 4.47% → 7.93% | Disabling retention increased CPU in this fixture. |
| GLX probe vs explicit Avalonia software, real app with the disclosure paths | 192.4 → 115.3 MiB | 34.3 → 38.0 MiB | 4.90% → 3.50% | Bypassing GLX avoided the driver load under Xvfb. |

On the 16 MiB L3 guest, `GC.GetConfigurationVariables()` reported an 8 MiB gen0 cap with concurrent workstation GC. The busy runs repeatedly collected with about 8 MiB in gen0. A smaller cap traded fewer committed pages for more collections and pauses. Disabling concurrent GC changed the reported default cap to 128 MiB without improving RSS. Repeating the conserve-memory trial on the final 500-row build saved 4.8 MiB RSS and 3.9 MiB of GC commit in that run. CPU was 3.9% with the setting and 5.2% in the comparison, within the run-to-run variation at this load. The product keeps the default GC settings given the modest savings and the need to check GC pauses with a live process list. `GCHeapAffinitizeMask` applies to server GC and this app uses one workstation heap. [Runtime GC configuration](https://learn.microsoft.com/en-us/dotnet/core/run-time-config/garbage-collector)

The Linux app still prefers hardware acceleration when GLX provides it and retains the software surface when it falls back to software. Avalonia probes GLX before it can reject llvmpipe, so the driver can remain mapped even while Skia draws to a software framebuffer. The Xvfb software-only trial establishes the size of that cost on this VM. A hardware-backed desktop run is needed before changing backend selection. [Avalonia Linux rendering options](https://github.com/AvaloniaUI/avalonia-docs/blob/main/docs/platform-specific-guides/linux.md)

## Real readers every five seconds

Native AOT instrumented copies on the small PID namespace. Each cell is before / after in MiB. Linux RSS and private are from the external sample. GC fields are from the same five-second interval in the app. Both runs ended with SIGTERM and exit code 0.

| Elapsed (s) | RSS | Private | Heap at last GC | Committed at last GC |
| ---: | ---: | ---: | ---: | ---: |
| 5 | 184.6 / 161.7 | 86.3 / 83.7 | 21.3 / 11.2 | 26.9 / 16.1 |
| 10 | 188.9 / 162.1 | 90.6 / 84.1 | 22.8 / 11.5 | 27.3 / 16.3 |
| 15 | 187.7 / 166.3 | 89.3 / 88.3 | 24.9 / 11.5 | 29.5 / 20.2 |
| 20 | 187.8 / 164.8 | 89.4 / 86.8 | 20.9 / 9.7 | 29.5 / 18.5 |
| 25 | 191.9 / 166.3 | 93.4 / 88.3 | 27.1 / 11.9 | 33.4 / 18.5 |
| 30 | 195.9 / 168.9 | 97.5 / 90.9 | 24.4 / 9.7 | 37.4 / 22.5 |
| 35 | 196.6 / 168.9 | 93.3 / 90.9 | 21.5 / 9.8 | 37.9 / 22.5 |
| 40 | 196.6 / 168.9 | 92.5 / 90.9 | 21.5 / 9.8 | 38.0 / 22.5 |
| 45 | 196.7 / 169.0 | 92.0 / 90.9 | 21.6 / 9.8 | 38.1 / 22.5 |
| 50 | 196.8 / 169.0 | 92.0 / 91.0 | 21.7 / 9.9 | 38.1 / 22.6 |
| 55 | 196.9 / 169.0 | 92.0 / 91.0 | 21.8 / 9.9 | 38.2 / 22.6 |
| 60 | 196.9 / 169.1 | 92.0 / 91.0 | 21.8 / 9.9 | 38.2 / 22.6 |

## Method

Create an instrumented scratch copy from each revision. The probe logs GC counters and the Linux process's own RSS and private pages every five seconds. It counts bytes allocated on the dispatcher around `MainWindow.Apply` and total bytes allocated by the process. Sources are copied from the worktree, including edits to tracked files.

```sh
probe=$(mktemp -d)/aktop
python3 scripts/memory-probe.py "$probe"
cd "$probe"
dotnet build src/Aktop -c Release -p:EnableSourceControlManagerQueries=false -p:EnableSourceLink=false -o out/jit
dotnet publish src/Aktop -c Release -r linux-x64 -p:PublishAot=true -p:TrimmerSingleWarn=false \
  -p:EnableSourceControlManagerQueries=false -p:EnableSourceLink=false -o out/aot
```

Run with the real readers for 65 seconds to capture the 60-second sample before shutdown. Repeat at 80 seconds with `AKTOP_PROBE=fake AKTOP_COUNT=500`, `1000` and `2000`. `AKTOP_PROBE=runtime`, `actors` and `blank` isolate the main startup phases. The probe also accepts `AKTOP_NO_RETAIN=1` and `AKTOP_SOFTWARE=1` for the two X11 comparisons.

```sh
xvfb-run -a -s '-screen 0 1360x900x24 -dpi 96 -nolisten tcp' \
  env LIBGL_ALWAYS_SOFTWARE=1 timeout --signal=TERM 65s ./out/aot/aktop > real.csv
```

For a separate JIT run, start `./out/jit/aktop` under Xvfb and let it warm. Collect counters before taking the heap dump because the dump induces a collection. Use the process PID as seen from the same PID namespace.

```sh
dotnet tool install --tool-path /tmp/aktop-tools dotnet-counters
dotnet tool install --tool-path /tmp/aktop-tools dotnet-gcdump
/tmp/aktop-tools/dotnet-counters collect -p "$pid" --counters System.Runtime \
  --refresh-interval 5 --duration 00:00:35 --format csv -o counters.csv
/tmp/aktop-tools/dotnet-gcdump collect -p "$pid" -o heap.gcdump
/tmp/aktop-tools/dotnet-gcdump report heap.gcdump
```

For a clean AOT binary, use `VmRSS` in `/proc/$pid/status` and `Rss`, `Pss`, `Private_Clean` and `Private_Dirty` in `/proc/$pid/smaps_rollup`. Group `/proc/$pid/smaps` by mapping pathname to identify mapped libraries and fonts. Subtract the `utime + stime` counts in `/proc/$pid/stat` over a timed window and divide by `getconf CLK_TCK` and elapsed seconds. Stop with `kill -TERM "$pid"` and check the exit status from `wait "$pid"`.

## Paired runs on the real process list

Single runs on this shared VM moved by several points of CPU from one run to the next, so the final check ran both AOT builds at the same time. Each round started `dev` at `08e1d21` and this branch on their own Xvfb displays at 1360×900, waited 60 seconds, then measured for 120 seconds. Both watched the machine's real process list of 355–393 processes.

| Round | dev CPU | branch CPU | dev RSS | branch RSS |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 6.42% | 6.35% | 191 MiB | 164 MiB |
| 2 | 5.67% | 7.47% | 191 MiB | 163 MiB |
| 3 | 6.16% | 5.59% | 187 MiB | 167 MiB |
| 4 | 6.69% | 6.40% | 189 MiB | 168 MiB |
| 5 | 9.68% | 8.54% | 190 MiB | 163 MiB |
| 6 | 6.71% | 6.91% | 186 MiB | 167 MiB |

RSS fell by about **22 MiB** in every round. CPU did not change: the mean paired difference was −0.01 points, and the branch was lower in four rounds out of six.

`perf record -F 499` on both builds for 60 seconds agreed. Each used 7.5% of one core. GC on the UI thread fell from 10.4% to 6.3% of samples, because unchanged rows no longer rebuild. GC on the worker threads rose from 3.4% to 6.3%, because they now build the sparkline history as immutable dictionaries. Akka's own code was 1.4% of samples, about 0.1% of a core. Most CPU went to Avalonia, Skia and the kernel formatting /proc files.

## Verification and next measurement

Release build and `win-x64`, `osx-arm64` and `osx-x64` RID builds completed with zero warnings. Three Release test runs each passed 192 tests with 15 platform skips. The Linux Native AOT publish produced zero IL2xxx and IL3xxx warnings.

The clean Native AOT builds ran for 60 seconds under Xvfb and exited with code 0 after SIGTERM. RSS was **192.1 → 169.6 MiB** and CPU was **3.70% → 2.83%** over the last 30 seconds. A separate run with 450 idle child processes and the real readers, matching the visible workload in [the CPU profile](cpu-profile.md), measured **7.63% → 4.67%** app CPU against the earlier 6.20% result. Xvfb used **0.60% → 0.47%**, compared with the earlier 0.27%. App RSS was **200.4 → 175.4 MiB**. Shared VM CPU samples are rough. The synthetic 1,000- and 2,000-row tests exercise a larger and different workload.

A separate minimized run used the instrumented AOT builds with 450 idle child processes. The X11 window was marked hidden and unmapped just after startup. Each run applied one startup frame and then stopped applying frames. Over the last 30 seconds, app CPU was **3.27% → 1.87%**, compared with 4.87% in the CPU profile. At 65 seconds app RSS was **188.7 → 166.5 MiB**. Xvfb reported 0.00% in both runs at the resolution of the process CPU counters.

The CPU drops in these two paragraphs did not hold up on the real process list. The paired runs below found no CPU change.

Measure X11 software and hardware sessions separately before changing graphics initialization. The next allocation capture should include the renderer and text shaping after `Apply` so that work can be matched to the multi-MiB/s process-wide allocation rate.
