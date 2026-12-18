using System.Diagnostics;
using System.Globalization;
using Aktop.Readers;
using Xunit;

namespace Aktop.Tests.MacOS;

public sealed class MacOSLiveSpecs(ITestOutputHelper output)
{
    [MacOSFact]
    public void Current_process_command_line_is_readable() =>
        LiveProcessCommandLine.Check(output, systemPid: 1);

    [MacOSFact]
    public async Task Current_process_parent_matches_ps()
    {
        var pid = Environment.ProcessId;
        var start = new ProcessStartInfo("/bin/ps")
        {
            RedirectStandardOutput = true,
            ArgumentList = { "-o", "ppid=", "-p", pid.ToString(CultureInfo.InvariantCulture) }
        };
        using var ps = Process.Start(start);
        Assert.NotNull(ps);
        var result = await ps.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await ps.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, ps.ExitCode);

        var parent = int.Parse(result, CultureInfo.InvariantCulture);
        var actual = ReadPresent(ReaderSet.Select().Processes, pid).ParentPid;
        output.WriteLine($"PID {pid} parent = {actual}, ps parent = {parent}");
        Assert.Equal(parent, actual);
    }

    [MacOSFact]
    public void Platform_reports_the_product_version_and_hardware()
    {
        var info = ReaderSet.Select().Platform.Read();

        var name = Assert.IsType<string>(info.OsName);
        Assert.StartsWith("macOS ", name);
        Assert.True(Version.TryParse(name["macOS ".Length..], out _));
        Assert.False(string.IsNullOrWhiteSpace(info.KernelVersion));
        Assert.False(string.IsNullOrWhiteSpace(info.CpuModel));
        Assert.True(info.LogicalCores > 0);
        Assert.InRange(Assert.IsType<DateTimeOffset>(info.BootTime), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow);
    }

    [MacOSFact]
    public void Machine_has_cpu_counters_memory_and_an_up_interface()
    {
        var readers = ReaderSet.Select();

        var cpu = readers.Cpu.Read();
        Assert.NotEmpty(cpu.Cores);
        Assert.Contains(cpu.Cores, core => core.Time.Total > 0 && core.Time.Busy is not null);
        Assert.True(cpu.Total.Total > 0);

        var memory = readers.Memory.Read();
        Assert.True(memory.TotalBytes > 0);
        Assert.True(memory.UsedBytes > 0);
        Assert.True(memory.AvailableBytes <= memory.TotalBytes);
        Assert.NotEmpty(readers.Network.Read().Interfaces);
    }

    [MacOSFact]
    public void A_local_volume_has_space()
    {
        var reader = ReaderSet.Select().Volumes;
        var volumes = reader.ListVolumes();

        Assert.Contains("/", volumes);
        Assert.Contains(volumes, id => reader.ReadVolume(id) switch
        {
            VolumeCounters reading => ReportVolume(id, reading),
            Gone => false
        });
    }

    [MacOSFact]
    public void Current_process_has_memory_threads_cpu_and_start_time()
    {
        var reader = ReaderSet.Select().Processes;
        Assert.Contains(Environment.ProcessId, reader.ListProcesses());

        var current = ReadPresent(reader, Environment.ProcessId);
        Assert.True(current.MemoryBytes > 0);
        Assert.True(current.ThreadCount > 0);
        Assert.True(current.CpuTime >= TimeSpan.Zero);
        Assert.InRange(Assert.IsType<DateTimeOffset>(current.StartTime), DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow);
    }

    [MacOSFact]
    public void Launchd_is_visible_with_its_name_and_root_owner()
    {
        var reader = ReaderSet.Select().Processes;
        Assert.Contains(1, reader.ListProcesses());

        var launchd = ReadPresent(reader, 1, includeIdentity: true);
        Assert.Equal("launchd", launchd.Name);
        Assert.Equal("root", launchd.Owner);
        output.WriteLine($"launchd memory bytes = {launchd.MemoryBytes?.ToString() ?? "n/a"}, " +
            $"threads = {launchd.ThreadCount?.ToString() ?? "n/a"}, CPU time = {launchd.CpuTime?.ToString() ?? "n/a"}, " +
            $"read bytes = {launchd.ReadBytes?.ToString() ?? "n/a"}, written bytes = {launchd.WrittenBytes?.ToString() ?? "n/a"}");
    }

    private static ProcessCounters ReadPresent(IProcessReader reader, int pid, bool includeIdentity = false) =>
        Assert.IsType<ProcessCounters>(reader.ReadProcess(pid, includeIdentity) switch
        {
            ProcessCounters reading => reading,
            Gone => null
        });

    private bool ReportVolume(string id, VolumeCounters reading)
    {
        output.WriteLine($"{id} ({reading.InstanceId}) has {reading.TotalBytes} total bytes, " +
            $"read bytes = {reading.ReadBytes?.ToString() ?? "n/a"}, written bytes = {reading.WrittenBytes?.ToString() ?? "n/a"}");
        Assert.Null(reading.BusyTime);
        return reading.TotalBytes > 0 && reading.InstanceId is not null;
    }
}
