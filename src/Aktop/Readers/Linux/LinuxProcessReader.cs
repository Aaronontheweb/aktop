using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Aktop.Readers.Linux;

internal sealed partial class LinuxProcessReader : IProcessReader
{
    private const int ScClkTck = 2; // _SC_CLK_TCK
    private readonly DateTimeOffset? _bootTime = LinuxCpuReader.ReadBootTime();
    private readonly long _clockTicksPerSecond = ReadClockTicks();
    private readonly Dictionary<uint, string> _users = Passwd.Parse(LinuxFiles.ReadOptional("/etc/passwd") ?? "");

    public ImmutableArray<int> ListProcesses()
    {
        try
        {
            var pids = ImmutableArray.CreateBuilder<int>();
            foreach (var path in Directory.EnumerateDirectories("/proc"))
            {
                if (int.TryParse(Path.GetFileName(path), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
                    pids.Add(pid);
            }
            return pids.ToImmutable();
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public ProcessReadResult ReadProcess(int pid)
    {
        var path = "/proc/" + pid.ToString(CultureInfo.InvariantCulture);
        string? stat;
        try
        {
            stat = LinuxFiles.ReadUnlessDenied(path + "/stat");
        }
        catch (IOException error) when (LinuxFiles.IsMissing(error))
        {
            return Gone.Instance;
        }

        var status = LinuxFiles.ReadOptional(path + "/status");
        var io = LinuxFiles.ReadOptional(path + "/io");
        if ((status is null || io is null) && !Directory.Exists(path))
            return Gone.Instance;

        var counters = stat is null ? default : ProcPidStat.Parse(stat, _clockTicksPerSecond, Environment.SystemPageSize);
        var uid = ProcPidStatus.ParseRealUid(status ?? "");
        var owner = uid is { } id ? _users.GetValueOrDefault(id) ?? id.ToString(CultureInfo.InvariantCulture) : null;
        var (read, written) = ProcPidIo.Parse(io ?? "");
        return new ProcessCounters(Stopwatch.GetElapsedTime(0),
            _bootTime + counters.SinceBoot, counters.Name, owner, counters.Threads,
            counters.CpuTime, counters.RssBytes, read, written);
    }

    private static long ReadClockTicks()
    {
        var ticks = Sysconf(ScClkTck);
        return ticks > 0 ? ticks : throw new InvalidOperationException("sysconf(_SC_CLK_TCK) did not return a clock frequency.");
    }

    [LibraryImport("libc", EntryPoint = "sysconf")]
    private static partial nint Sysconf(int name);
}
