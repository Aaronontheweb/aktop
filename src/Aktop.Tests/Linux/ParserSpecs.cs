using Aktop.Readers;
using Aktop.Readers.Linux;
using Xunit;

namespace Aktop.Tests.Linux;

public sealed class ParserSpecs
{
    [Theory]
    [InlineData("", null)]
    [InlineData("\0", null)]
    [InlineData("/bin/echo\0hello\0world\0", "/bin/echo hello world")]
    [InlineData("/bin/echo\0hello", "/bin/echo hello")]
    [InlineData("/bin/echo\0\0world\0", "/bin/echo  world")]
    [InlineData("/bin/echo\0\0", "/bin/echo ")]
    public void Command_line_joins_NUL_separated_arguments(string text, string? expected) =>
        Assert.Equal(expected, LinuxProcessReader.ParseCommandLine(text));

    [Fact]
    public void Cpu_totals_and_cores_include_iowait_in_idle_and_count_guest_time_once()
    {
        const string text = """
            cpu  220 14 35 290 20 6 8 4 90 10
            cpu0 100 4 15 190 13 2 3 1 50 8
            cpu2 120 10 20 100 7 4 5 3 40 2
            intr 126
            btime 1700000000
            """;
        var reading = LinuxCpuReader.Parse(text);

        Assert.Equal(new CpuTime(287, 597, 234, 49), reading.Total);
        Assert.Collection(reading.Cores,
            core => Assert.Equal(new CoreTime("0", new CpuTime(125, 328, 104, 20)), core),
            core => Assert.Equal(new CoreTime("2", new CpuTime(162, 269, 130, 29)), core));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), LinuxCpuReader.ParseBootTime(text));
    }

    [Fact]
    public void Memory_uses_available_memory_and_reports_disk_cache_and_swap_in_bytes()
    {
        const string text = """
            MemTotal:        8192000 kB
            MemFree:          500000 kB
            MemAvailable:    6048000 kB
            Cached:          3000000 kB
            SwapCached:       100000 kB
            SwapTotal:       2048000 kB
            SwapFree:        1024000 kB
            """;
        Assert.Equal(new MemoryReading(2195456000, 8388608000, 1048576000, 2097152000, 6193152000, 3072000000, 512000000),
            LinuxMemoryReader.Parse(text));
        Assert.Null(LinuxMemoryReader.Parse("MemTotal: 1000 kB").UsedBytes);
    }

    [Fact]
    public void Network_keeps_loopback_and_sums_receive_and_transmit_errors_and_drops()
    {
        const string text = """
            Inter-|   Receive                                                |  Transmit
             face |bytes packets errs drop fifo frame compressed multicast|bytes packets errs drop fifo colls carrier compressed
                lo: 12000 12 0 0 0 0 0 0 12000 12 0 0 0 0 0 0
              eno1: 56001 23 2 3 0 0 0 5 76002 34 7 11 0 0 0 0
            """;
        var timestamp = TimeSpan.FromSeconds(3);
        var reading = LinuxNetworkReader.Parse(text, timestamp);

        Assert.Equal(timestamp, reading.Timestamp);
        Assert.Collection(reading.Interfaces,
            row => Assert.Equal(new InterfaceCounters("lo", 12000, 12000, 0, 0, true), row),
            row => Assert.Equal(new InterfaceCounters("eno1", 56001, 76002, 9, 14), row));
    }

    [Fact]
    public void Mountinfo_keeps_one_mount_per_device_and_decodes_mount_point_escapes()
    {
        const string text = """
            30 18 8:1 /somewhere /bind-copy rw - ext4 /dev/sda1 rw
            31 18 8:1 / / rw shared:1 - ext4 /dev/sda1 rw
            32 18 8:1 / /another-bind rw - ext4 /dev/sda1 rw
            33 18 0:41 / /sys rw - sysfs sysfs rw
            34 18 0:42 / /net rw - nfs server:/data rw
            35 18 0:43 / /share rw - cifs //server/share rw
            36 18 7:0 / /snap/example/50 ro - squashfs /dev/loop0 ro
            37 18 7:1 / /loop rw - ext4 /dev/loop1 rw
            38 18 259:3 / /media/backup\040disk\011tag\012line\134040 rw - xfs /dev/nvme0n1p3 rw
            """;

        Assert.Collection(MountInfo.Parse(text).OrderBy(mount => mount.Point, StringComparer.Ordinal),
            mount => Assert.Equal(new MountInfo.Mount("/", "8:1", true), mount),
            mount => Assert.Equal(new MountInfo.Mount("/media/backup disk\ttag\nline\\040", "259:3", true), mount));
    }

    [Fact]
    public void Block_stat_converts_sectors_to_bytes_and_reads_busy_milliseconds()
    {
        var (read, written, busy) = BlockStat.Parse(" 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17\n");

        Assert.Equal(1536UL, read);
        Assert.Equal(3584UL, written);
        Assert.Equal(TimeSpan.FromMilliseconds(10), busy);
    }

    [Fact]
    public void Process_stat_uses_the_last_closing_parenthesis_and_converts_ticks_and_pages()
    {
        const string text = "431 (job ) S (worker)) S 1 2 3 4 5 6 7 8 9 10 205 90 11 12 13 14 8 0 12345 900000 25 0 0";
        var reading = ProcPidStat.Parse(text, ticksPerSecond: 250, pageSize: 16384);

        Assert.Equal("job ) S (worker)", reading.Name);
        Assert.Equal(1, reading.ParentPid);
        Assert.Equal(TimeSpan.FromSeconds(49.38), reading.SinceBoot);
        Assert.Equal(TimeSpan.FromSeconds(1.18), reading.CpuTime);
        Assert.Equal(409600UL, reading.RssBytes);
        Assert.Equal(8, reading.Threads);
    }

    [Fact]
    public void Process_status_uses_the_real_uid()
    {
        const string text = "Name:\tworker\nUid:\t1000\t0\t0\t0\nGid:\t123\t456\t456\t456\n";

        Assert.Equal(1000U, ProcPidStatus.ParseRealUid(text));
        Assert.Null(ProcPidStatus.ParseRealUid("Name:\tworker\n"));
        Assert.Equal("worker", Passwd.Parse("root:x:0:0:root:/root:/bin/bash\nworker:x:1000:1000::/home/worker:/bin/sh\n")[1000]);
    }

    [Theory]
    [InlineData("rchar: 1\nwchar: 2\nread_bytes: 4096\nwrite_bytes: 0\ncancelled_write_bytes: 99", 4096UL, 0UL)]
    [InlineData("write_bytes: 512\n", null, 512UL)]
    [InlineData("", null, null)]
    public void Process_io_uses_disk_bytes_and_keeps_unavailable_counters_null(
        string text, ulong? read, ulong? written)
    {
        Assert.Equal((read, written), ProcPidIo.Parse(text));
    }

    [Theory]
    [InlineData("NAME=Ubuntu\nPRETTY_NAME=\"Ubuntu 24.04 LTS\"\nVERSION_ID=\"24.04\"", "Ubuntu 24.04 LTS")]
    [InlineData("""PRETTY_NAME="Test \"edition\" \$5 \\ path" """, "Test \"edition\" $5 \\ path")]
    [InlineData("PRETTY_NAME='A literal $ sign'", "A literal $ sign")]
    [InlineData("PRETTY_NAME=Debian", "Debian")]
    [InlineData("NAME=Debian", null)]
    public void Os_release_reads_the_pretty_name(string text, string? name)
    {
        Assert.Equal(name, OsRelease.Parse(text));
    }

    [Fact]
    public void Cpuinfo_leaves_the_model_missing_on_arm64_when_the_kernel_omits_it()
    {
        const string arm64 = """
            processor       : 0
            BogoMIPS        : 50.00
            Features        : fp asimd evtstrm aes pmull sha1 sha2 crc32
            CPU implementer : 0x41
            CPU architecture: 8
            CPU part        : 0xd0c
            """;
        Assert.Null(CpuInfo.Parse(arm64));
        Assert.Equal("Example CPU @ 2.00 GHz", CpuInfo.Parse("processor\t: 0\nmodel name\t: Example CPU @ 2.00 GHz\n"));
        Assert.Equal(TimeSpan.FromSeconds(9876.54), ProcUptime.Parse("9876.54 1234.00\n"));
    }
}
