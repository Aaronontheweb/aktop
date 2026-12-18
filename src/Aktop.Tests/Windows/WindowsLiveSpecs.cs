using System.Diagnostics;
using System.Globalization;
using Aktop.Readers;
using Xunit;

namespace Aktop.Tests.Windows;

public sealed class WindowsLiveSpecs(ITestOutputHelper output)
{
    [WindowsFact]
    public void Current_process_command_line_is_readable() =>
        LiveProcessCommandLine.Check(output, systemPid: 4);

    [WindowsFact]
    public async Task Current_process_parent_matches_win32_process()
    {
        var pid = Environment.ProcessId;
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true,
            ArgumentList =
            {
                "-NoProfile", "-NonInteractive", "-Command",
                FormattableString.Invariant($"(Get-CimInstance Win32_Process -Filter 'ProcessId = {pid}' -ErrorAction Stop).ParentProcessId")
            }
        };
        using var powershell = Process.Start(start);
        Assert.NotNull(powershell);
        var result = await powershell.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await powershell.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, powershell.ExitCode);

        var parent = int.Parse(result, CultureInfo.InvariantCulture);
        var actual = ReaderSet.Select().Processes.ReadProcess(pid) switch
        {
            ProcessCounters reading => reading.ParentPid,
            Gone => null
        };
        output.WriteLine($"PID {pid} parent = {actual}, Win32_Process parent = {parent}");
        Assert.Equal(parent, actual);
    }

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
    public void System_process_is_in_the_snapshot()
    {
        var reader = ReaderSet.Select().Processes;

        Assert.Contains(4, reader.ListProcesses());
    }

    [WindowsFact]
    public void System_account_process_has_counters_even_when_its_owner_is_unavailable()
    {
        var reader = ReaderSet.Select().Processes;
        ProcessCounters? counters = reader.ReadProcess(4, includeIdentity: true) switch
        {
            ProcessCounters reading => reading,
            Gone => null
        };

        Assert.NotNull(counters);
        Assert.Equal("System", counters.Name);
        Assert.Null(counters.Owner);
        Assert.NotNull(counters.MemoryBytes);
        Assert.NotNull(counters.CpuTime);
        Assert.True(counters.ThreadCount > 0);
        Assert.NotNull(counters.ReadBytes);
        Assert.NotNull(counters.WrittenBytes);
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
