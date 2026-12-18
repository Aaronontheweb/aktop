using System.Globalization;
using Aktop.Readers;
using Aktop.Readers.Linux;
using Xunit;

namespace Aktop.Tests.Linux;

public sealed class LiveReaderSpecs(ITestOutputHelper output)
{
    [LinuxFact]
    public void Current_process_command_line_is_readable() =>
        LiveProcessCommandLine.Check(output, systemPid: 1);

    [LinuxFact]
    public void Current_process_owner_is_read_only_when_requested()
    {
        var reader = ReaderSet.Select().Processes;
        var pid = Environment.ProcessId;

        Assert.Null(ReadOwner(includeIdentity: false));
        Assert.Equal(Environment.UserName, ReadOwner(includeIdentity: true));

        string? ReadOwner(bool includeIdentity) => reader.ReadProcess(pid, includeIdentity) switch
        {
            ProcessCounters reading => reading.Owner,
            Gone => throw new InvalidOperationException("The current process was reported gone.")
        };
    }

    [LinuxFact]
    public void Current_process_parent_matches_proc_status()
    {
        var pid = Environment.ProcessId;
        var status = File.ReadLines($"/proc/{pid}/status").Single(line => line.StartsWith("PPid:", StringComparison.Ordinal));
        var parent = int.Parse(status.AsSpan(5), CultureInfo.InvariantCulture);
        var actual = ReaderSet.Select().Processes.ReadProcess(pid) switch
        {
            ProcessCounters reading => reading.ParentPid,
            Gone => null
        };

        output.WriteLine($"PID {pid} parent = {actual}, /proc status parent = {parent}");
        Assert.Equal(parent, actual);
    }

    [LinuxFact]
    public void Process_file_reads_preserve_utf8_across_buffer_boundaries()
    {
        var path = Path.GetTempFileName();
        try
        {
            foreach (var text in new[] { "", "worker café", new string('a', 4095) + "é" + new string('b', 4096) })
            {
                File.WriteAllText(path, text);
                Assert.Equal((text, false), LinuxFiles.ReadProcessFile(path));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [LinuxFact]
    public void Current_process_has_an_identity_and_resident_memory()
    {
        var readers = ReaderSet.Select();
        var pid = Environment.ProcessId;

        Assert.Contains(pid, readers.Processes.ListProcesses());
        var reading = readers.Processes.ReadProcess(pid) switch
        {
            ProcessCounters process => process,
            Gone => throw new InvalidOperationException("The current process was reported gone.")
        };

        Assert.False(string.IsNullOrEmpty(reading.Name));
        Assert.True(reading.StartTime <= DateTimeOffset.UtcNow);
        Assert.True(reading.StartTime >= readers.Platform.Read().BootTime);
        Assert.True(reading.ThreadCount > 0);
        Assert.True(reading.MemoryBytes > 0);
        Assert.True(reading.MemoryBytes <= readers.Memory.Read().TotalBytes);
        Assert.True(reading.CpuTime >= TimeSpan.Zero);
        Assert.True(reading.ReadBytes.HasValue);
        Assert.True(reading.WrittenBytes.HasValue);
    }

    [LinuxFact]
    public void This_machine_has_cpu_counters_and_local_volume_space()
    {
        var readers = ReaderSet.Select();

        var cpu = readers.Cpu.Read();
        Assert.NotEmpty(cpu.Cores);
        Assert.True(cpu.Total.Total > 0);

        var volumes = readers.Volumes.ListVolumes();
        Assert.NotEmpty(volumes);
        Assert.Contains(volumes, id => readers.Volumes.ReadVolume(id) switch
        {
            VolumeCounters volume => volume.InstanceId is not null && volume.TotalBytes > 0 &&
                                     volume.UsedBytes <= volume.TotalBytes,
            Gone => false
        });
    }

    [LinuxFact]
    public void Absent_processes_and_mounts_are_gone()
    {
        var readers = ReaderSet.Select();
        Assert.True(readers.Processes.ReadProcess(int.MaxValue) switch
        {
            ProcessCounters => false,
            Gone => true
        });
        Assert.True(readers.Volumes.ReadVolume("/" + Guid.NewGuid()) switch
        {
            VolumeCounters => false,
            Gone => true
        });
    }
}
