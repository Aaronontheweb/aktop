using System.Buffers.Binary;
using Aktop.Readers;
using Aktop.Readers.MacOS;
using Xunit;

namespace Aktop.Tests.MacOS;

public sealed class MacOSReadingSpecs
{
    [Fact]
    public void Process_arguments_skip_the_executable_path_padding_and_environment()
    {
        var buffer = "\u0004\0\0\0/opt/bin/worker\0\0\0worker\0\0--label\0café\0KEY=value\0"u8;
        Assert.Equal("worker  --label café", MacOSProcessArguments.Parse(buffer));
        Assert.Null(MacOSProcessArguments.Parse(buffer[..2]));
        Assert.Null(MacOSProcessArguments.Parse(buffer[..^12]));
        Assert.Null(MacOSProcessArguments.Parse("\0\0\0\0/opt/bin/worker\0"u8));
    }

    [Theory]
    [InlineData(125, 3, false, null, 24_000_000UL)] // Native arm64
    [InlineData(1, 1, false, null, 1_000_000_000UL)] // Native Intel
    [InlineData(1, 1, true, 24_000_000UL, 24_000_000UL)] // Intel under Rosetta
    public void Process_cpu_time_uses_the_kernel_clock(
        uint numerator, uint denominator, bool translated, ulong? frequency, ulong ticks)
    {
        var clock = new MacOSProcessClock(new MacOSTimebase { Numerator = numerator, Denominator = denominator },
            translated, frequency);
        Assert.Equal(TimeSpan.FromSeconds(1.5), clock.Convert(ticks, ticks / 2));
    }

    [Fact]
    public void Translated_cpu_time_is_unavailable_without_a_kernel_frequency()
    {
        var clock = new MacOSProcessClock(new MacOSTimebase { Numerator = 1, Denominator = 1 }, true, null);
        Assert.Null(clock.Convert(1, 1));
    }

    [Fact]
    public void Core_ticks_count_nice_as_user_and_sum_without_32_bit_overflow()
    {
        var reading = MacOSCoreTicks.Aggregate(
        [
            new MacOSCoreTicks { User = uint.MaxValue, System = 15, Idle = 75, Nice = 10 },
            new MacOSCoreTicks { User = 10, System = 20, Idle = 60, Nice = 10 }
        ]);

        const ulong user = uint.MaxValue + 10UL;
        Assert.Equal(new CpuTime(user + 55, user + 190, user + 20, 35), reading.Total);
        Assert.Collection(reading.Cores,
            core => Assert.Equal(new CoreTime("0", new CpuTime(user + 15, user + 90, user, 15)), core),
            core => Assert.Equal(new CoreTime("1", new CpuTime(40, 100, 20, 20)), core));
    }

    [Theory]
    [InlineData(50, 10, 5, 20, 4, 49, 51, 30)]
    [InlineData(3, 4, 7, 25, 8, 15, 85, 29)]
    [InlineData(80, 10, 25, 20, 15, 110, 0, 30)]
    public void Memory_moves_purgeable_pages_from_app_use_to_cache(
        uint anonymous, uint purgeable, uint wired, uint external, uint compressed,
        ulong used, ulong available, ulong cached)
    {
        const ulong pageSize = 16_384;
        var vm = new MacOSVmStatistics
        {
            Internal = anonymous, Purgeable = purgeable, Wired = wired, External = external, Compressor = compressed,
            Free = 12, Speculative = 4
        };
        var swap = new MacOSSwapUsage { Used = 1_024, Total = 8_192 };

        Assert.Equal(new MemoryReading(used * pageSize, 100 * pageSize, 1_024, 8_192,
                available * pageSize, cached * pageSize, 8 * pageSize),
            MacOSMemory.Calculate(vm, pageSize, 100 * pageSize, swap));
    }

    [Fact]
    public void Swap_is_reported_when_page_stats_are_unavailable()
    {
        var swap = new MacOSSwapUsage { Used = 1_024, Total = 8_192 };
        Assert.Equal(new MemoryReading(null, 16_384, 1_024, 8_192), MacOSMemory.Calculate(null, 4096, 16_384, swap));
    }

    [Fact]
    public void Process_identity_reads_the_parent_pid_real_uid_and_microsecond_start_time()
    {
        var bytes = new byte[648];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, 1_700_000_000);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 123_456);
        "aktiv-é\0unused"u8.CopyTo(bytes.AsSpan(243, 17));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(392), 501);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(560), 73);

        var start = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).AddTicks(1_234_560);
        Assert.Equal(new MacOSProcessIdentity("aktiv-é", 501, start, 73), MacOSProcessIdentity.Parse(bytes));
        Assert.Throws<FormatException>(() => MacOSProcessIdentity.Parse(bytes.AsSpan(0, 647)));
    }

    [Theory]
    [InlineData(1, "en0", true)]
    [InlineData(0, "en0", false)] // Down
    [InlineData(1, null, false)] // Removed before if_indextoname
    public void Interface_list_walks_two_records_and_keeps_64_bit_counters(int flags, string? name, bool include)
    {
        const int firstSize = 180; // if_msghdr2 plus the link address
        var bytes = new byte[firstSize + 160];
        WriteInterface(bytes.AsSpan(0, firstSize), 7, flags);
        WriteInterface(bytes.AsSpan(firstSize), 1, 0x9);
        var timestamp = TimeSpan.FromSeconds(1);
        var reading = MacOSInterfaceList.Parse(bytes, timestamp, index => index == 1 ? "lo0" : name);

        var loopback = new InterfaceCounters("lo0", 0x3_0000_0000, 0x4_0000_0000, 0x2_0000_0005, 0x5_0000_0000, true);
        Assert.Equal(timestamp, reading.Timestamp);
        if (include)
            Assert.Equal([loopback with { Id = "en0", IsLoopback = false }, loopback], reading.Interfaces.ToArray());
        else
            Assert.Equal(loopback, Assert.Single(reading.Interfaces));
    }

    [Fact]
    public void Interface_list_skips_address_messages()
    {
        var bytes = new byte[8 + 160];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, 8);
        bytes[2] = 5;
        bytes[3] = 0xc; // RTM_NEWADDR
        WriteInterface(bytes.AsSpan(8), 4, 1);

        Assert.Equal("en0", Assert.Single(MacOSInterfaceList.Parse(bytes, default, _ => "en0").Interfaces).Id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(159)]
    [InlineData(161)]
    public void Interface_list_rejects_invalid_lengths(ushort length)
    {
        var bytes = new byte[160];
        WriteInterface(bytes, 1, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, length);
        Assert.Throws<FormatException>(() => MacOSInterfaceList.Parse(bytes, default, _ => "lo0"));
    }

    [Theory]
    [InlineData("/dev/disk3s1", "disk3")]
    [InlineData("/dev/disk12", "disk12")]
    [InlineData("/dev/disk3s1s1", "disk3")]
    [InlineData("com.apple.os.update-ABC@/dev/disk3s1", "disk3")]
    [InlineData("/dev/disk", null)]
    [InlineData("/dev/disk3s", null)]
    [InlineData("/dev/disk3s1invalid", null)]
    [InlineData("/dev/disk3sX", null)]
    [InlineData("map auto_home", null)]
    public void Volume_source_maps_to_its_whole_disk(string source, string? expected) =>
        Assert.Equal(expected, MacOSMount.WholeDiskName(source));

    [Theory]
    [InlineData("/", 0x101001U, "com.apple.os.update-ABC@/dev/disk3s1", true)]
    [InlineData("/System/Volumes/Update/mnt1", 0x1001U, "com.apple.os.update-ABC@/dev/disk3s1", false)]
    [InlineData("/System/Volumes/Update/mnt1", 0x40001001U, "/dev/disk3s1s1", false)]
    [InlineData("/System/Volumes/VM", 0x101000U, "/dev/disk3s4", false)]
    [InlineData("/Volumes/Backup", 0x1000U, "/dev/disk4s1", true)]
    [InlineData("/Volumes/ReadOnly", 0x1001U, "/dev/disk4s2", true)]
    [InlineData("/Volumes/Network", 0U, "user@host:/share", false)]
    public void Volumes_keep_the_root_and_browsable_local_mounts(string path, uint flags, string source, bool included) =>
        Assert.Equal(included, MacOSMount.ShouldInclude(path, flags, source));

    private static void WriteInterface(Span<byte> bytes, ushort index, int flags)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)bytes.Length);
        bytes[2] = 5;
        bytes[3] = 0x12;
        BinaryPrimitives.WriteInt32LittleEndian(bytes[8..], flags);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[12..], index);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[64..], 0x1_0000_0002);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[80..], 0x1_0000_0003);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[96..], 0x3_0000_0000);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[104..], 0x4_0000_0000);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[128..], 0x5_0000_0000);
    }
}
