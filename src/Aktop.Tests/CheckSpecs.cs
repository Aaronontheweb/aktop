using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

public sealed class CheckSpecs
{
    [Fact]
    public void Counts_missing_fields_for_other_owners_and_reports_unknown_owners_separately()
    {
        var sample = 0;
        var readers = new FakeReaders
        {
            ProcessList = () =>
            {
                sample++;
                return [1, 2, 3, 4, 5, 6, 7];
            },
            Process = pid =>
            {
                var row = new ProcessCounters(TimeSpan.FromSeconds(sample), FakeReaders.Start, "test", "someone-else",
                    1, TimeSpan.Zero, 0, 0, 0);
                return pid switch
                {
                    1 => row with { Owner = "me", CpuTime = null, ReadBytes = null },
                    2 => row,
                    3 => row with { CpuTime = null, MemoryBytes = null, ThreadCount = null, WrittenBytes = null },
                    4 => row with { Owner = null, CpuTime = null, MemoryBytes = null },
                    5 => row with { StartTime = FakeReaders.Start.AddSeconds(sample) },
                    6 => row with { Owner = sample == 1 ? row.Owner : null },
                    _ => Gone.Instance
                };
            }
        };

        using var report = new StringWriter();
        Check.WriteReport(report, readers.All, new CheckAccess("me", "no"), TimeSpan.Zero);

        Assert.Equal(2, sample);
        Assert.Contains("Platform: Test OS, kernel 1.0, X64, Test CPU, 4 logical cores", report.ToString());
        var lines = report.ToString().ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("Processes: 6", lines);
        Assert.Contains("Other-user processes: 4", lines);
        Assert.Contains("Other-user CPU time n/a: 2", lines);
        Assert.Contains("Other-user memory n/a: 1", lines);
        Assert.Contains("Other-user threads n/a: 1", lines);
        Assert.Contains("Other-user disk I/O n/a: 2", lines);
        Assert.Contains("Other-user owner n/a: 1", lines);
        Assert.Contains("Processes with unknown owner: 1", lines);
    }

    [Fact]
    public void Reports_live_machine_counters_and_unavailable_sources()
    {
        var sample = 0UL;
        var readers = new FakeReaders
        {
            Cpu = () => new CpuCounters(new CpuTime(++sample, 2 * sample), []),
            Network = () => new NetworkCounters(TimeSpan.FromSeconds(sample), [new InterfaceCounters("eth0", 0, 0)]),
            VolumeList = () => ["present", "gone"],
            Volume = id => id == "present"
                ? new VolumeCounters(default, id, "Volume", 1, 2, null, null, null)
                : Gone.Instance
        };

        using var report = new StringWriter();
        Check.WriteReport(report, readers.All, new CheckAccess("me", "yes (root)"), TimeSpan.Zero);

        var lines = report.ToString().ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("Full access: yes (root)", lines);
        Assert.Contains("CPU: read", lines);
        Assert.Contains("Memory: n/a", lines);
        Assert.Contains("Network: read", lines);
        Assert.Contains("Volumes: read", lines);
    }
}
