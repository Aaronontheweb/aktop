using System.Globalization;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop;

internal static class Check
{
    public static int Run()
    {
        if (OperatingSystem.IsWindows())
            CheckAccess.AttachParentConsole();

        var access = CheckAccess.Read();
        WriteReport(Console.Out, ReaderSet.Select(), access, TimeSpan.FromSeconds(1));

        if (access.SecureExecution is { } secure)
        {
            Console.WriteLine($"Secure execution: {(secure ? "yes" : "no")}");
            Console.WriteLine($"Native graphics libraries: {ProbeGraphicsLibraries()}");
        }

        return 0;
    }

    internal static void WriteReport(TextWriter output, ReaderSet readers, CheckAccess access, TimeSpan interval)
    {
        var platform = readers.Platform.Read();
        var before = Sample.Read(readers);
        Thread.Sleep(interval);
        var now = Sample.Read(readers);

        output.WriteLine($"Platform: {platform.OsName ?? "n/a"}, kernel {platform.KernelVersion ?? "n/a"}, " +
            $"{platform.Architecture}, {platform.CpuModel ?? "n/a"}, {platform.LogicalCores} logical cores");
        output.WriteLine($"Full access: {access.FullAccess}");
        output.WriteLine($"Process owner comparison: {access.Owner}");
        WriteProcesses(output, before.Processes, now.Processes, access.Owner);

        var busy = Rates.Delta(now.Cpu.Total.Busy, before.Cpu.Total.Busy);
        var total = Rates.Delta(now.Cpu.Total.Total, before.Cpu.Total.Total);
        var networkBefore = before.Network.Interfaces.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var networkElapsed = now.Network.Timestamp - before.Network.Timestamp;
        var networkRead = now.Network.Interfaces.Any(row =>
            networkBefore.TryGetValue(row.Id, out var previous) &&
            HasIoRate(row.ReceivedBytes, row.SentBytes, previous.ReceivedBytes, previous.SentBytes, networkElapsed));
        var volumesRead = now.Volumes.Any(row => row.Value.TotalBytes.HasValue ||
            (before.Volumes.TryGetValue(row.Key, out var previous) && row.Value.InstanceId == previous.InstanceId &&
                HasIoRate(row.Value.ReadBytes, row.Value.WrittenBytes, previous.ReadBytes, previous.WrittenBytes,
                    row.Value.Timestamp - previous.Timestamp)));
        output.WriteLine($"CPU: {Status(total > 0 && busy <= total)}");
        output.WriteLine($"Memory: {Status(now.Memory.UsedBytes.HasValue && now.Memory.TotalBytes.HasValue)}");
        output.WriteLine($"Network: {Status(networkRead)}");
        output.WriteLine($"Volumes: {Status(volumesRead)}");

        output.WriteLine("Limits:");
        foreach (var limit in platform.Limits)
            output.WriteLine($"- {limit}");
    }

    private static void WriteProcesses(TextWriter output, Dictionary<int, ProcessCounters> before,
        Dictionary<int, ProcessCounters> now, string owner)
    {
        var other = 0;
        var cpu = 0;
        var memory = 0;
        var threads = 0;
        var io = 0;
        var ownerUnavailable = 0;
        var ownerUnknown = 0;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var (pid, process) in now)
        {
            before.TryGetValue(pid, out var previous);
            if (!process.StartTime.HasValue || process.StartTime != previous?.StartTime)
                previous = null;

            var lastKnownOwner = process.Owner ?? previous?.Owner;
            if (lastKnownOwner is null)
            {
                ownerUnknown++;
                continue;
            }

            if (string.Equals(lastKnownOwner, owner, comparison))
                continue;

            other++;
            if (!process.MemoryBytes.HasValue)
                memory++;
            if (!process.ThreadCount.HasValue)
                threads++;
            if (process.Owner is null)
                ownerUnavailable++;

            var elapsed = process.Timestamp - (previous?.Timestamp ?? process.Timestamp);
            if (!Rates.TimePercent(process.CpuTime, previous?.CpuTime, elapsed).HasValue)
                cpu++;
            if (!HasIoRate(process.ReadBytes, process.WrittenBytes, previous?.ReadBytes, previous?.WrittenBytes, elapsed))
                io++;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            Processes: {now.Count}
            Other-user processes: {other}
            Other-user CPU time n/a: {cpu}
            Other-user memory n/a: {memory}
            Other-user threads n/a: {threads}
            Other-user disk I/O n/a: {io}
            Other-user owner n/a: {ownerUnavailable}
            Processes with unknown owner: {ownerUnknown}
            """));
    }

    private static bool HasIoRate(ulong? read, ulong? written, ulong? previousRead, ulong? previousWritten, TimeSpan elapsed) =>
        Rates.PerSecond(read, previousRead, elapsed).HasValue && Rates.PerSecond(written, previousWritten, elapsed).HasValue;

    private static string Status(bool read) => read ? "read" : "n/a";

    private static string ProbeGraphicsLibraries()
    {
        try
        {
            using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(1, 1));
            using var buffer = new HarfBuzzSharp.Buffer();
            return Status(surface is not null);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or TypeInitializationException)
        {
            return $"n/a ({error.GetBaseException().Message})";
        }
    }

    private sealed record Sample(CpuCounters Cpu, MemoryReading Memory, NetworkCounters Network,
        Dictionary<string, VolumeCounters> Volumes, Dictionary<int, ProcessCounters> Processes)
    {
        public static Sample Read(ReaderSet readers)
        {
            var cpu = readers.Cpu.Read();
            var memory = readers.Memory.Read();
            var network = readers.Network.Read();
            var volumes = new Dictionary<string, VolumeCounters>(StringComparer.Ordinal);
            foreach (var id in readers.Volumes.ListVolumes())
            {
                VolumeCounters? volume = readers.Volumes.ReadVolume(id) switch
                {
                    VolumeCounters reading => reading,
                    Gone => null
                };
                if (volume is not null)
                    volumes[id] = volume;
            }

            var processes = new Dictionary<int, ProcessCounters>();
            foreach (var pid in readers.Processes.ListProcesses())
            {
                ProcessCounters? process = readers.Processes.ReadProcess(pid, includeIdentity: true) switch
                {
                    ProcessCounters reading => reading,
                    Gone => null
                };
                if (process is not null)
                    processes[pid] = process;
            }

            return new Sample(cpu, memory, network, volumes, processes);
        }
    }
}
