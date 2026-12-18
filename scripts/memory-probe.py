"""Copy the tracked sources to a scratch directory and instrument the scratch app.
Run from the repository root. The destination must not already exist.
"""

from pathlib import Path
import shutil
import subprocess
import sys

root = Path(sys.argv[1]).resolve()
root.mkdir()
tracked = subprocess.check_output(["git", "ls-files", "-z"]).split(b"\0")
for entry in filter(None, tracked):
    source = Path(entry.decode())
    target = root / source
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, target)

app = root / "src/Aktop"
shutil.copyfile(root / "src/Aktop.Tests/FakeReaders.cs", app / "ProbeReaders.cs")
(app / "Probe.cs").write_text(r'''
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Aktop.Readers;
using Aktop.Tests;

namespace Aktop;

internal static class Probe
{
    internal static readonly string Mode = Environment.GetEnvironmentVariable("AKTOP_PROBE") ?? "real";
    private static long _frames, _frameBytes;
    private static int _rows;

    public static void Frame(long allocated, int rows)
    {
        Interlocked.Add(ref _frameBytes, allocated);
        Interlocked.Increment(ref _frames);
        Volatile.Write(ref _rows, rows);
    }

    public static Timer Start()
    {
        Console.WriteLine(string.Join(",", GC.GetConfigurationVariables().Select(x => $"{x.Key}={x.Value}")));
        Console.WriteLine("sample,cpu_ms,vmrss_kib,rss_kib,private_kib,anonymous_kib,managed_bytes,"
            + "heap_at_gc_bytes,committed_at_gc_bytes,gen0_before_gc_bytes,allocated_bytes,gen0,gen1,gen2,"
            + "pause_ms,frames,frame_bytes,rows");
        return new Timer(_ =>
        {
            var gc = GC.GetGCMemoryInfo();
            var status = File.ReadAllLines("/proc/self/status");
            var smaps = File.ReadAllLines("/proc/self/smaps_rollup");
            static string Kb(string[] lines, string key) =>
                lines.First(l => l.StartsWith(key + ":", StringComparison.Ordinal)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1];
            using var proc = Process.GetCurrentProcess();
            var privateKiB = int.Parse(Kb(smaps, "Private_Dirty")) + int.Parse(Kb(smaps, "Private_Clean"));
            var gen0 = gc.GenerationInfo.IsEmpty ? 0 : gc.GenerationInfo[0].SizeBeforeBytes;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"mem,{proc.TotalProcessorTime.TotalMilliseconds:F0},{Kb(status, "VmRSS")},{Kb(smaps, "Rss")},{privateKiB},{Kb(smaps, "Anonymous")},{GC.GetTotalMemory(false)},{gc.HeapSizeBytes},{gc.TotalCommittedBytes},{gen0},{GC.GetTotalAllocatedBytes()},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{GC.GetTotalPauseDuration().TotalMilliseconds:F1},{Volatile.Read(ref _frames)},{Volatile.Read(ref _frameBytes)},{Volatile.Read(ref _rows)}"));
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public static int RunWithoutWindow()
    {
        using var stopping = new ManualResetEventSlim();
        using var signal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stopping.Set();
        });
        using var host = Mode == "runtime" ? null : MonitorHost.Build(Readers());
        host?.StartAsync().GetAwaiter().GetResult();
        stopping.Wait();
        host?.StopAsync().GetAwaiter().GetResult();
        return 0;
    }

    public static ReaderSet Readers()
    {
        var real = ReaderSet.Select();
        if (Mode == "real")
            return real;
        var count = int.Parse(Environment.GetEnvironmentVariable("AKTOP_COUNT") ?? "0");
        var pids = Enumerable.Range(10_001, count).ToImmutableArray();
        var names = pids.Select(pid => $"worker-{pid}").ToArray();
        var clock = Stopwatch.StartNew();
        return real with
        {
            Processes = new FakeReaders
            {
                ProcessList = () => pids,
                Process = pid =>
                {
                    var time = clock.Elapsed;
                    var i = pid - 10_001;
                    return new ProcessCounters(time, FakeReaders.Start, names[i], "worker", 2,
                        time * ((i % 20) * .002 + .001), (ulong)(20_000_000 + i * 4096),
                        (ulong)(time.TotalSeconds * (4096 + i)), 0, ParentPid: i == 0 ? 0 : 10_001 + (i - 1) / 8);
                },
                CommandLine = pid => Environment.GetEnvironmentVariable("AKTOP_NO_CMD") == "1"
                    ? null : $"worker-{pid} --queue metrics --config /home/worker/.config/example/settings.yaml --interval=2 --quiet"
            }
        };
    }
}
''')


def edit(path, old, new):
    file = app / path
    text = file.read_text()
    assert old in text
    file.write_text(text.replace(old, new, 1))


edit("Program.cs", "var startedAt", '''using var probe = Probe.Start();
        if (Probe.Mode is "runtime" or "actors")
            return Probe.RunWithoutWindow();

        var startedAt''')
edit("Program.cs", "UseRetainedFramebuffer = true", '''UseRetainedFramebuffer = Environment.GetEnvironmentVariable("AKTOP_NO_RETAIN") != "1",
                RenderingMode = Environment.GetEnvironmentVariable("AKTOP_SOFTWARE") == "1"
                    ? [X11RenderingMode.Software] : [X11RenderingMode.Glx, X11RenderingMode.Software]''')
edit("App.axaml.cs", "var readers = ReaderSet.Select();", '''if (Probe.Mode == "blank")
            {
                var signal = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                    System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
                    {
                        context.Cancel = true;
                        Dispatcher.UIThread.Post(() => desktop.Shutdown());
                    });
                desktop.MainWindow = new Window { Width = 1280, Height = 820, Content = new TextBlock { Text = "aktop" } };
                desktop.Exit += (_, _) => signal.Dispose();
                return;
            }
            var readers = Probe.Readers();''')
edit("Actors/WindowActor.cs", "view.Apply(frame);", '''var allocated = GC.GetAllocatedBytesForCurrentThread();
            view.Apply(frame);
            Probe.Frame(GC.GetAllocatedBytesForCurrentThread() - allocated, frame.Processes.Count);''')
