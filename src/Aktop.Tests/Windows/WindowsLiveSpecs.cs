using Aktop.Readers;
using Xunit;

namespace Aktop.Tests.Windows;

public sealed class WindowsLiveSpecs
{
    [WindowsFact]
    public void Current_process_has_start_time_cpu_and_working_set()
    {
        var readers = ReaderSet.Select();
        var reader = readers.Processes;
        var pids = reader.ListProcesses();
        Assert.Contains(Environment.ProcessId, pids);
        Assert.DoesNotContain(0, pids);
        ProcessCounters? counters = reader.ReadProcess(Environment.ProcessId) switch
        {
            ProcessCounters reading => reading,
            Gone => null
        };

        Assert.NotNull(counters);
        Assert.InRange(Assert.IsType<DateTimeOffset>(counters.StartTime), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow);
        Assert.True(counters.CpuTime >= TimeSpan.Zero);
        Assert.InRange(Assert.IsType<ulong>(counters.MemoryBytes), 4096UL,
            Assert.IsType<ulong>(readers.Memory.Read().TotalBytes));
        Assert.True(counters.ThreadCount > 0);
        Assert.False(string.IsNullOrWhiteSpace(counters.Name));
    }

    [WindowsFact]
    public void System_process_is_present_even_when_access_is_denied()
    {
        var reader = ReaderSet.Select().Processes;
        var isPresent = reader.ReadProcess(4) switch
        {
            ProcessCounters => true,
            Gone => false
        };

        Assert.True(isPresent);
    }

    [WindowsFact]
    public void Machine_has_cores_fixed_volumes_network_and_memory()
    {
        var readers = ReaderSet.Select();
        var platform = readers.Platform.Read();
        Assert.False(string.IsNullOrWhiteSpace(platform.KernelVersion));
        Assert.InRange(Assert.IsType<DateTimeOffset>(platform.BootTime), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow);
        var cpu = readers.Cpu.Read();
        Assert.NotEmpty(cpu.Cores);
        Assert.Equal(platform.LogicalCores, cpu.Cores.Length);
        Assert.Equal(cpu.Cores.Length, cpu.Cores.Select(core => core.Id).Distinct().Count());
        Assert.True(cpu.Total.Total > 0);
        Assert.Contains(readers.Volumes.ListVolumes(), id => readers.Volumes.ReadVolume(id) switch
        {
            VolumeCounters reading => reading.TotalBytes > 0 && reading.InstanceId is not null,
            Gone => false
        });
        Assert.NotEmpty(readers.Network.Read().Interfaces);
        var memory = readers.Memory.Read();
        Assert.True(memory.TotalBytes > 0);
        Assert.True(memory.AvailableBytes <= memory.TotalBytes);
        Assert.True(memory.CachedBytes > 0);
    }
}
