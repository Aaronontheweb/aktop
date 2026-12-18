# CPU profiling for issue #42

## Native AOT before and after

Both builds ran with 456 processes, including 450 idle children. CPU is percent of one core. RSS is `VmRSS` at the end of each 30-second sample.

| Window | App CPU before | App CPU after | App RSS before | App RSS after | Xvfb CPU before → after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Full | 31.97% | 6.20% | 202.21 MiB | 192.78 MiB | 2.03% → 0.27% |
| Minimized | 13.33% | 4.87% | 200.59 MiB | 186.34 MiB | 0.00% → 0.00% |

Full-window CPU fell by 80.6%. Minimized CPU fell by 63.5%. The measured premium for the visible dashboard fell from 18.63 to 1.33 points of CPU. The baseline minimized repeat was 13.90% and 200.36 MiB. Its thread counters attributed 8.33 points to user time and 4.73 points to kernel time on .NET worker threads, and 0.87 points to the timer thread.

## Native AOT intermediate runs

| Frame interval | Scheduler tick | Procfs reader | X11 framebuffer | Window | App CPU | App RSS |
| --- | --- | --- | --- | --- | ---: | ---: |
| 1 s | 10 ms | Standard | Default | Full | 15.96% | 210.79 MiB |
| 1 s | 10 ms | Direct | Default | Full | 13.93% | 201.42 MiB |
| 1 s | 10 ms | Direct | Default | Minimized | 15.73% | 196.07 MiB |
| 1 s | 100 ms | Standard | Default | Full | 14.97% | 207.05 MiB |
| 1 s | 100 ms | Standard | Default | Minimized | 6.47% | 199.88 MiB |
| 1 s | 100 ms | Direct | Default | Full | 11.90% | 201.14 MiB |
| 1 s | 100 ms | Direct | Default | Minimized | 4.03% | 194.40 MiB |

## Changes and measured effects

Each comparison changes one setting or read path. These sequential runs share a virtual machine, so the differences include run-to-run variation.

| Controlled comparison | Before | After | CPU change |
| --- | ---: | ---: | ---: |
| Frame interval from 100 ms to 1 s, full | 31.97% | 15.96% | −16.01 points |
| Scheduler tick from 10 ms to 100 ms with direct procfs reads, full | 13.93% | 11.90% | −2.03 points |
| Scheduler tick from 10 ms to 100 ms with direct procfs reads, minimized | 15.73% | 4.03% | −11.70 points |
| Standard reader to direct procfs reads at 100 ms scheduler tick, full | 14.97% | 11.90% | −3.07 points |
| Standard reader to direct procfs reads at 100 ms scheduler tick, minimized | 6.47% | 4.03% | −2.43 points |
| Default to retained X11 software framebuffer, full | 11.90% | 6.20% | −5.70 points |

The 1-second frame interval batches independent readings at the cadence of the fastest sampler. The table can now show a new sample or reorder up to about a second after a reading arrives. Filtering, sorting by clicking a column, scrolling, and hovering still run on the UI thread as input arrives. The 1-second CPU/memory/network and 2-second process/volume poll settings, 60-second machine histories, and 30-sample process sparklines remain in use.

The 100 ms scheduler tick groups nearby deadlines. Each sampler still owns its timer, and process start offsets are still spread across the poll interval. Delivery has coarser timing, and rate calculations still use elapsed time between actual reads. The dashboard keeps its `Become` behaviors and the window applies and acknowledges the frame on the synchronized dispatcher. With direct procfs reads and the window minimized, the measured .NET timer thread went from 1.17 to 0.10 points of CPU and worker threads went from 14.50 to 3.90 points.

The Linux process reader opens the three short procfs files read-only, reads into a stack buffer, and closes the descriptor after every read. It grows the buffer for a larger file and decodes UTF-8 once after reading. This avoids `FileStream` buffering, file metadata queries, and advisory locking on each poll. Permission errors still produce unavailable metrics, and the disappearing-process paths still produce `Gone`. With 10 ms scheduler ticks the direct reader showed a full-window improvement but a higher minimized sample, so the matched comparison at 100 ms ticks is the evidence for retaining it.

The X11 software renderer retains the window framebuffer across draws so Avalonia can reuse its contents. This saved 5.70 points in the full-window sample and reduced RSS by 8.36 MiB in that run. The two minimized samples with the tuned scheduler and direct reader were 4.03% and 4.87%. A framebuffer benefit is expected only while rendering.

## Method

The baseline was `dc799205f4c3f9f742b6d4649761546d2563d4a4`. Runs used Linux x64, a KVM guest reporting an Intel Core i9-9900K with eight logical CPUs, .NET SDK 11.0.101, and Xvfb at 1360×900×24 and 96 DPI with software rendering. Builds and tests ran outside the measurement windows. The harness created and reaped the idle children, sent SIGTERM to each app, and checked its exit code. The X11 iconification helper honored `xdotool windowminimize`, set `_NET_WM_STATE_HIDDEN`, and unmapped the window. The minimized traces contain no frame application. The optional visible window with collapsed panels was skipped.

The installed `dotnet-trace` 10.0.750501 reserves `cpu-sampling` for `collect-linux`, which uses perf events. The JIT captures used `dotnet-trace collect --profile dotnet-sampled-thread-time --duration 00:00:30`. Rankings use raw EventPipe managed samples with recognizable wait leaves filtered out. Each retained sample counts once. Inclusive shares count the sample once for each method on its stack. Exclusive shares count only its leaf. These shares estimate the distribution of the sampled work. Native rasterization, kernel work, and unresolved stacks are underrepresented. Using raw counts also avoids attributing the time between sparse samples to the last observed method.

The runtime counters came from separate 30-second `dotnet-counters` windows on the warmed full-window JIT build using `EventCounters\System.Runtime`.

## JIT hot paths

All four captures began after 60 seconds of warm-up with 455 processes in the JIT app's PID namespace. Counts and shares below refer to the filtered managed samples. The denominator fell from 1,712 to 495 with the full window and from 1,576 to 278 minimized.

| Area | Full before | Full after | Minimized before | Minimized after |
| --- | ---: | ---: | ---: | ---: |
| Readers | 793 (46.32%) | 133 (26.87%) | 1149 (72.91%) | 144 (51.80%) |
| Actor plumbing | 124 (7.24%) | 34 (6.87%) | 148 (9.39%) | 23 (8.27%) |
| Dashboard state | 1 (0.06%) | 0 | 1 (0.06%) | 1 (0.36%) |
| UI layout and render | 631 (36.86%) | 232 (46.87%) | 0 | 0 |
| Runtime or unattributed | 163 (9.52%) | 96 (19.39%) | 278 (17.64%) | 110 (39.57%) |

Baseline reader leaves concentrated in opening procfs files and reading through `BufferedFileStreamStrategy`. File metadata and locking were visible as `FStat` and `FLock`. The full-window capture showed process-table refresh, text shaping, glyph drawing, and geometry drawing. A profiled mailbox includes the work it calls, including the reader, so the inclusive mailbox ranking also reflects procfs cost.

After the changes, the UI accounted for a larger share of a smaller full-window sample set. The minimized samples still concentrate in the Linux reader and runtime, with 23 samples attributed to actor plumbing and one to dashboard state. The small dashboard-state counts gave little reason to change its immutable snapshot model. Monitor lock contention was zero in both counter windows.

| Counter | Before | After |
| --- | ---: | ---: |
| Allocation (MB/s, mean) | 10.74 | 3.78 |
| Gen 0 collections (total) | 136 | 15 |
| Gen 1 collections (total) | 104 | 15 |
| Gen 2 collections (total) | 92 | 1 |
| Thread-pool threads (mean) | 9.0 | 9.0 |
| Thread-pool completed work (items/s, mean) | 512.3 | 340.3 |
| Thread-pool queue length (peak sampled) | 0 | 0 |
| Monitor lock contentions (total) | 0 | 0 |

## Remaining cost

The final minimized sample used 4.87% of one core. Of that, 2.80 points were kernel time on .NET worker threads. The full-window run used 1.33 points more in the app, plus 0.27 points in Xvfb. The full-window result remains above the low-single-digit target in this software-rendered test.

A later profile with about 370 real processes attributed 20% of CPU samples to the Linux kernel formatting procfs files. The process sampler now reads the owner and command line on its first poll and when the process name changes. It carries those values forward on subsequent polls. On Linux this saves the longest of the three procfs reads, `/proc/<pid>/status`, on every steady poll. macOS also skips the username lookup on those polls.

Four paired runs of `dev` and this change, side by side on about 327 real processes, measured **7.33% → 6.22%** of one core on average, and the change was lower in every round. A perf profile of both builds put the drop in kernel time on the worker threads at **1.54% → 1.34%** of one core, with no total change in that single 60-second sample. The saving is somewhere between those two figures.

Further Linux reader work could test reuse of procfs descriptors. It would need a descriptor budget and explicit checks for process exit and PID reuse. Polling processes less often would cut reader and scheduler work at the cost of slower updates and lower-resolution sparklines. Replacing per-process actors with a shared sampling actor would change failure isolation and timer ownership. That is outside the teaching design. A hardware-accelerated desktop run would establish the rendering cost for that environment before further graphics changes.

## Verification

- `dotnet build -c Release` reported zero warnings and zero errors.
- Three `dotnet test -c Release` runs each passed 118 tests, with 9 Windows- or macOS-only tests skipped on Linux.
- `dotnet publish src/Aktop -c Release -r linux-x64 -p:PublishAot=true -p:TrimmerSingleWarn=false` completed with zero IL2xxx and IL3xxx warnings.
- The Native AOT app exited with status 0 on SIGTERM in both final window states.

## Ranked samples

Ranks are global within each capture and metric. Rows are grouped by subsystem. Inclusive counts overlap across callers.

<details>
<summary>Baseline full · inclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Runtime or unattributed | `Thread.StartCallback` | 1362 | 79.56% |
| 4 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerThreadStart` | 1007 | 58.82% |
| 5 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerDoWork` | 1006 | 58.76% |
| 6 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 1004 | 58.64% |
| 2 | Actor plumbing | `ActorCell.Invoke` | 1039 | 60.69% |
| 3 | Actor plumbing | `ActorBase.AroundReceive` | 1039 | 60.69% |
| 7 | Actor plumbing | `UntypedActor.Receive` | 977 | 57.07% |
| 8 | Actor plumbing | `Mailbox.Execute` | 894 | 52.22% |
| 9 | Actor plumbing | `ProcessSampler.Read` | 780 | 45.56% |
| 10 | Readers | `LinuxProcessReader.ReadProcess` | 760 | 44.39% |
| 11 | Readers | `LinuxFiles.ReadUnlessDenied` | 752 | 43.93% |
| 12 | Readers | `SafeFileHandle.Open` | 353 | 20.62% |
| 13 | Readers | `OSFileStreamStrategy..ctor` | 353 | 20.62% |
| 14 | UI layout and render | `X11PlatformThreading.RunLoop` | 347 | 20.27% |
| 15 | UI layout and render | `Avalonia.ClassicDesktopStyleApplicationLifetimeExtensions.StartWithClassicDesktopLifetime` | 347 | 20.27% |
| 16 | UI layout and render | `ClassicDesktopStyleApplicationLifetime.StartCore` | 347 | 20.27% |
| 17 | UI layout and render | `Dispatcher.PushFrame` | 347 | 20.27% |
| 18 | UI layout and render | `DispatcherFrame.Run` | 347 | 20.27% |
| 19 | UI layout and render | `Dispatcher.MainLoop` | 347 | 20.27% |
| 20 | UI layout and render | `Environment.CallEntryPoint` | 347 | 20.27% |

</details>

<details>
<summary>Baseline full · exclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Readers | `Interop+Sys.Open` | 257 | 15.01% |
| 2 | Readers | `BufferedFileStreamStrategy.ReadSpan` | 248 | 14.49% |
| 5 | Readers | `GC.<AllocateUninitializedArray>g__AllocateNewArrayWorker&#124;77_0` | 55 | 3.21% |
| 8 | Readers | `Interop+Sys.<FStat>g____PInvoke&#124;126_0` | 44 | 2.57% |
| 10 | Readers | `Interop+Sys.<Close>g____PInvoke&#124;11_0` | 41 | 2.39% |
| 11 | Readers | `LinuxProcessReader.ReadProcess` | 37 | 2.16% |
| 14 | Readers | `Interop+Sys.SetErrNo` | 32 | 1.87% |
| 16 | Readers | `Interop+Sys.<FLock>g____PInvoke&#124;24_0` | 25 | 1.46% |
| 3 | Runtime or unattributed | `LowLevelLifoSemaphore.MaybeWakeWaiterSlow` | 134 | 7.83% |
| 17 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 23 | 1.34% |
| 19 | Runtime or unattributed | `Interop+Sys.LowLevelMonitor_Release` | 22 | 1.29% |
| 4 | UI layout and render | `ProcessTable.Refresh` | 71 | 4.15% |
| 7 | UI layout and render | `DrawingContextImpl.DrawGlyphRun` | 48 | 2.80% |
| 9 | UI layout and render | `Avalonia.Harfbuzz.HarfBuzzTextShaper.ShapeText` | 44 | 2.57% |
| 12 | UI layout and render | `DrawingContextImpl.DrawGeometry` | 35 | 2.04% |
| 13 | UI layout and render | `Buffer.BulkMoveWithWriteBarrier` | 33 | 1.93% |
| 15 | UI layout and render | `RuntimeHelpers.<GetHashCode>g__GetHashCodeWorker&#124;15_0` | 30 | 1.75% |
| 18 | UI layout and render | `SkiaSharp.SKCanvas.DrawPath` | 22 | 1.29% |
| 20 | UI layout and render | `X11PlatformThreading.Wakeup` | 20 | 1.17% |
| 6 | Actor plumbing | `Dashboard.Record` | 49 | 2.86% |

</details>

<details>
<summary>Baseline minimized · inclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Runtime or unattributed | `Thread.StartCallback` | 1576 | 100.00% |
| 2 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerThreadStart` | 1501 | 95.24% |
| 3 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerDoWork` | 1500 | 95.18% |
| 4 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 1486 | 94.29% |
| 19 | Runtime or unattributed | `LowLevelLifoSemaphore.MaybeWakeWaiterSlow` | 170 | 10.79% |
| 20 | Runtime or unattributed | `PortableThreadPool+WorkerThread.MaybeAddWorkingWorker` | 169 | 10.72% |
| 5 | Actor plumbing | `Mailbox.Execute` | 1290 | 81.85% |
| 6 | Actor plumbing | `ActorCell.Invoke` | 1289 | 81.79% |
| 7 | Actor plumbing | `ActorBase.AroundReceive` | 1289 | 81.79% |
| 8 | Actor plumbing | `ReceiveActor+<>c__DisplayClass19_0`1` | 1201 | 76.21% |
| 9 | Actor plumbing | `PollingActor+<>c__DisplayClass6_0.<.ctor>b__0` | 1175 | 74.56% |
| 10 | Actor plumbing | `ProcessSampler.Read` | 1112 | 70.56% |
| 11 | Readers | `LinuxFiles.ReadUnlessDenied` | 1089 | 69.10% |
| 12 | Readers | `LinuxProcessReader.ReadProcess` | 1087 | 68.97% |
| 13 | Readers | `SafeFileHandle.Open` | 509 | 32.30% |
| 14 | Readers | `OSFileStreamStrategy..ctor` | 509 | 32.30% |
| 15 | Readers | `IO.StreamReader.ReadToEnd` | 472 | 29.95% |
| 16 | Readers | `IO.StreamReader.ReadBuffer` | 463 | 29.38% |
| 17 | Readers | `BufferedFileStreamStrategy.ReadSpan` | 463 | 29.38% |
| 18 | Readers | `Interop+Sys.Open` | 367 | 23.29% |

</details>

<details>
<summary>Baseline minimized · exclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Readers | `BufferedFileStreamStrategy.ReadSpan` | 396 | 25.13% |
| 2 | Readers | `Interop+Sys.Open` | 367 | 23.29% |
| 5 | Readers | `Interop+Sys.<Close>g____PInvoke&#124;11_0` | 69 | 4.38% |
| 6 | Readers | `Interop+Sys.<FStat>g____PInvoke&#124;126_0` | 69 | 4.38% |
| 7 | Readers | `Interop+Sys.<FLock>g____PInvoke&#124;24_0` | 57 | 3.62% |
| 9 | Readers | `GC.<AllocateUninitializedArray>g__AllocateNewArrayWorker&#124;77_0` | 48 | 3.05% |
| 10 | Readers | `LinuxProcessReader.ReadProcess` | 44 | 2.79% |
| 12 | Readers | `OSFileStreamStrategy.Read` | 27 | 1.71% |
| 15 | Readers | `Interop+Sys.SetErrNo` | 23 | 1.46% |
| 16 | Readers | `Interop+Sys.<FLock>g____PInvoke&#124;25_0` | 21 | 1.33% |
| 20 | Readers | `Interop+Sys.<FileSystemSupportsLocking>g____PInvoke&#124;22_0` | 7 | 0.44% |
| 3 | Runtime or unattributed | `LowLevelLifoSemaphore.MaybeWakeWaiterSlow` | 170 | 10.79% |
| 8 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 51 | 3.24% |
| 11 | Runtime or unattributed | `TimerQueue.FireNextTimers` | 28 | 1.78% |
| 14 | Runtime or unattributed | `TimerQueue.TimerThread` | 24 | 1.52% |
| 17 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerDoWork` | 14 | 0.89% |
| 18 | Runtime or unattributed | `Interop+Sys.LowLevelMonitor_Release` | 12 | 0.76% |
| 4 | Actor plumbing | `Dashboard.Record` | 87 | 5.52% |
| 13 | Actor plumbing | `HashedWheelTimerScheduler.InternalScheduleTellOnce` | 24 | 1.52% |
| 19 | Actor plumbing | `Interop+Sys.GetTimestamp` | 7 | 0.44% |

</details>

<details>
<summary>After full · inclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Runtime or unattributed | `Thread.StartCallback` | 336 | 67.88% |
| 2 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerThreadStart` | 250 | 50.51% |
| 6 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerDoWork` | 178 | 35.96% |
| 7 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 176 | 35.56% |
| 3 | Actor plumbing | `ActorCell.Invoke` | 199 | 40.20% |
| 4 | Actor plumbing | `ActorBase.AroundReceive` | 199 | 40.20% |
| 5 | Actor plumbing | `ReceiveActor+<>c__DisplayClass19_0`1` | 185 | 37.37% |
| 8 | Actor plumbing | `Mailbox.Run` | 161 | 32.53% |
| 20 | Actor plumbing | `PollingActor+<>c__DisplayClass6_0.<.ctor>b__0` | 140 | 28.28% |
| 9 | UI layout and render | `X11PlatformThreading.RunLoop` | 157 | 31.72% |
| 10 | UI layout and render | `Avalonia.ClassicDesktopStyleApplicationLifetimeExtensions.StartWithClassicDesktopLifetime` | 157 | 31.72% |
| 11 | UI layout and render | `ClassicDesktopStyleApplicationLifetime.StartCore` | 157 | 31.72% |
| 12 | UI layout and render | `Dispatcher.PushFrame` | 157 | 31.72% |
| 13 | UI layout and render | `DispatcherFrame.Run` | 157 | 31.72% |
| 14 | UI layout and render | `Dispatcher.MainLoop` | 157 | 31.72% |
| 15 | UI layout and render | `Environment.CallEntryPoint` | 157 | 31.72% |
| 16 | UI layout and render | `Program.Main` | 157 | 31.72% |
| 17 | UI layout and render | `ClassicDesktopStyleApplicationLifetime.Start` | 157 | 31.72% |
| 18 | UI layout and render | `Dispatcher.ExecuteJobsCore` | 151 | 30.51% |
| 19 | UI layout and render | `DispatcherOperation.Execute` | 150 | 30.30% |

</details>

<details>
<summary>After full · exclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Runtime or unattributed | `LowLevelLifoSemaphore.Wait` | 72 | 14.55% |
| 11 | Runtime or unattributed | `LowLevelLifoSemaphore.MaybeWakeWaiterSlow` | 12 | 2.42% |
| 14 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 10 | 2.02% |
| 2 | Readers | `LinuxFiles.Open` | 42 | 8.48% |
| 3 | Readers | `LinuxFiles.ReadProcessFile` | 38 | 7.68% |
| 7 | Readers | `LinuxFiles.Close` | 16 | 3.23% |
| 12 | Readers | `BufferedFileStreamStrategy.Read` | 12 | 2.42% |
| 17 | Readers | `Interop+Sys.Open` | 7 | 1.41% |
| 18 | Readers | `LinuxProcessReader.ReadProcess` | 6 | 1.21% |
| 4 | UI layout and render | `Avalonia.Harfbuzz.HarfBuzzTextShaper.ShapeText` | 29 | 5.86% |
| 5 | UI layout and render | `Buffer.BulkMoveWithWriteBarrier` | 26 | 5.25% |
| 6 | UI layout and render | `DrawingContextImpl.DrawGlyphRun` | 18 | 3.64% |
| 8 | UI layout and render | `DrawingContextImpl.DrawGeometry` | 15 | 3.03% |
| 10 | UI layout and render | `RuntimeHelpers.<GetHashCode>g__GetHashCodeWorker&#124;15_0` | 12 | 2.42% |
| 13 | UI layout and render | `Avalonia.Media.TextFormatting.TextLayout.CreateTextLines` | 11 | 2.22% |
| 15 | UI layout and render | `GlyphRunImpl.CreateFont` | 8 | 1.62% |
| 16 | UI layout and render | `Array.Copy` | 7 | 1.41% |
| 19 | UI layout and render | `Buffers.SharedArrayPool`1` | 6 | 1.21% |
| 20 | UI layout and render | `Buffers.SharedArrayPool`1` | 6 | 1.21% |
| 9 | Actor plumbing | `Dashboard.Record` | 14 | 2.83% |

</details>

<details>
<summary>After minimized · inclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Runtime or unattributed | `Thread.StartCallback` | 278 | 100.00% |
| 2 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerThreadStart` | 262 | 94.24% |
| 3 | Runtime or unattributed | `PortableThreadPool+WorkerThread.WorkerDoWork` | 186 | 66.91% |
| 4 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 186 | 66.91% |
| 12 | Runtime or unattributed | `LowLevelLifoSemaphore.Wait` | 76 | 27.34% |
| 17 | Runtime or unattributed | `LowLevelLifoSemaphore.MaybeWakeWaiterSlow` | 19 | 6.83% |
| 18 | Runtime or unattributed | `PortableThreadPool+WorkerThread.MaybeAddWorkingWorker` | 19 | 6.83% |
| 5 | Actor plumbing | `ActorCell.Invoke` | 166 | 59.71% |
| 6 | Actor plumbing | `Mailbox.ProcessMailbox` | 166 | 59.71% |
| 7 | Actor plumbing | `ActorBase.AroundReceive` | 165 | 59.35% |
| 8 | Actor plumbing | `ReceiveActor+<>c__DisplayClass19_0`1` | 156 | 56.12% |
| 9 | Actor plumbing | `PollingActor+<>c__DisplayClass6_0.<.ctor>b__0` | 148 | 53.24% |
| 11 | Actor plumbing | `ProcessSampler.Read` | 110 | 39.57% |
| 14 | Actor plumbing | `ReceiveActor.OnReceive` | 39 | 14.03% |
| 10 | Readers | `LinuxProcessReader.ReadProcess` | 110 | 39.57% |
| 13 | Readers | `LinuxFiles.ReadProcessFile` | 51 | 18.35% |
| 15 | Readers | `LinuxFiles.Open` | 36 | 12.95% |
| 16 | Readers | `LinuxFiles.ReadUnlessDenied` | 22 | 7.91% |
| 19 | Readers | `LinuxFiles.Close` | 17 | 6.12% |
| 20 | Readers | `LinuxVolumeReader.ReadVolume` | 15 | 5.40% |

</details>

<details>
<summary>After minimized · exclusive top 20</summary>

| Rank | Area | Method | Samples | Share |
| ---: | --- | --- | ---: | ---: |
| 1 | Runtime or unattributed | `LowLevelLifoSemaphore.Wait` | 76 | 27.34% |
| 4 | Runtime or unattributed | `LowLevelLifoSemaphore.MaybeWakeWaiterSlow` | 19 | 6.83% |
| 7 | Runtime or unattributed | `ThreadPoolWorkQueue.Dispatch` | 9 | 3.24% |
| 13 | Runtime or unattributed | `TimerQueue.TimerThread` | 3 | 1.08% |
| 14 | Runtime or unattributed | `PortableThreadPool+CpuUtilizationReader.get_CurrentUtilization` | 2 | 0.72% |
| 15 | Runtime or unattributed | `Interop+Sys.LowLevelMonitor_Release` | 2 | 0.72% |
| 2 | Readers | `LinuxFiles.ReadProcessFile` | 50 | 17.99% |
| 3 | Readers | `LinuxFiles.Open` | 36 | 12.95% |
| 5 | Readers | `LinuxFiles.Close` | 17 | 6.12% |
| 6 | Readers | `BufferedFileStreamStrategy.Read` | 13 | 4.68% |
| 10 | Readers | `LinuxProcessReader.ReadProcess` | 6 | 2.16% |
| 11 | Readers | `SpanHelpers.MemmoveNative` | 4 | 1.44% |
| 12 | Readers | `Interop+Sys.Open` | 3 | 1.08% |
| 16 | Readers | `RuntimeHelpers.<GetHashCode>g__GetHashCodeWorker&#124;15_0` | 2 | 0.72% |
| 19 | Readers | `Array.Copy` | 1 | 0.36% |
| 8 | Actor plumbing | `HashedWheelTimerScheduler.InternalScheduleTellOnce` | 8 | 2.88% |
| 9 | Actor plumbing | `Dashboard.Record` | 7 | 2.52% |
| 17 | Actor plumbing | `ActorCell.SendMessage` | 1 | 0.36% |
| 18 | Actor plumbing | `ModuleHandle.GetModuleType` | 1 | 0.36% |
| 20 | Actor plumbing | `Collections.Immutable.ImmutableList`1+Node` | 1 | 0.36% |

</details>
