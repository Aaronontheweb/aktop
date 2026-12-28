#### 0.1.2 December 28 2026 ####

* Updated Akka.NET and Akka.Hosting to 1.6.0-rc.1 for the Native AOT desktop builds. (#75)
* Made the sampling and Avalonia rendering code easier to follow. The dashboard continues collecting samples while the window is busy or minimized. (#76)

#### 0.1.1 December 20 2026 ####

* Fixed memory growth while aktop runs. The per-core CPU graphs now reuse one gradient brush instead of creating a new one for every sample, so memory stays flat instead of climbing over time. (#73)

#### 0.1.0 December 18 2026 ####

The first release of aktop, a desktop system monitor for Windows, macOS and Linux built with Avalonia and Akka.NET 1.6.

* Reads the real machine on all three OSes: CPU per core with clock speed, load and temperatures where the OS reports them; memory and swap; network per interface; disks per volume; battery; and every process. Anything an OS doesn't let a standard user read shows "n/a".
* Process table with a share of the whole machine's CPU per process (millicores on hover), memory, disk I/O, threads, command lines, sparklines, filtering, sorting and a tree view. In the tree, apps started from a desktop shell or service manager appear as top-level rows.
* Graph tooltips, a CPU core layout summary, and an adjustable refresh rate.
* One actor per source that can be polled, and can fail, on its own. Each actor owns its timer, and frames reach the window on Akka's synchronized dispatcher. See `docs/design.md`.
* Native AOT binaries for win-x64, linux-x64, osx-arm64 and osx-x64, plus an `aktop.app` bundle on macOS. Against a self-contained JIT build, Native AOT reaches its first frame 0.5 to 2.2 s sooner and uses 29 to 37% less memory. See "Native AOT vs JIT" in the README.
* Optional install scripts that grant the rights needed to read other users' process counters, such as disk I/O on Linux, and `aktop --check` to show what this machine lets aktop read. See `docs/full-access.md`.
* Silent by default; set `AKTOP_LOG` to see Akka's log.
