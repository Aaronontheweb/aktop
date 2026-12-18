using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

// DashboardState is plain data, so these tests need no actor system and no clock.
public sealed class DashboardStateSpecs
{
    private static long At(double seconds) => (long)(seconds * Stopwatch.Frequency);

    private static MemorySample Memory(ulong used) => new(new MemoryReading(used, 100, null, null));

    private static ProcessUsage Process(int pid) => new(pid, null, $"p{pid}", null, null, null, null, null, null);

    [Fact]
    public void Battery_frames_keep_the_latest_result_and_preserve_previous_snapshots()
    {
        var initial = DashboardState.Empty.TakeFrame(0).Frame;
        var reading = new BatteryReading(82, BatteryState.Discharging, false, TimeSpan.FromMinutes(134));
        var state = DashboardState.Empty.Record(new BatterySample(reading), 1);
        Assert.True(state.Changed);
        var (drawn, frame) = state.TakeFrame(1);
        var unavailable = drawn.Record(new BatterySample(Unavailable.Instance), 2).TakeFrame(2).Frame;
        var removed = drawn.Record(new BatterySample(NoBattery.Instance), 3).TakeFrame(3).Frame;

        Assert.Equal((BatteryReadResult)NoBattery.Instance, initial.Battery);
        Assert.Equal((BatteryReadResult)reading, frame.Battery);
        Assert.Equal((BatteryReadResult)Unavailable.Instance, unavailable.Battery);
        Assert.Equal((BatteryReadResult)NoBattery.Instance, removed.Battery);
    }

    [Fact]
    public void A_reading_marks_the_state_changed_and_taking_a_frame_clears_it()
    {
        var state = DashboardState.Empty.Record(Memory(10), At(1));
        Assert.True(state.Changed);

        var (next, frame) = state.TakeFrame(At(1));
        Assert.False(next.Changed);
        Assert.Equal(1, frame.Sequence);
        Assert.Equal(10UL, frame.Memory!.UsedBytes);

        var (_, second) = next.Record(Memory(20), At(2)).TakeFrame(At(2));
        Assert.Equal(2, second.Sequence);
        Assert.Equal(new double?[] { 10, 20 }, second.MemoryHistory.Select(point => point.Value));
    }

    [Fact]
    public void Independent_cpu_sensors_keep_their_latest_values_and_clear_unavailable_readings()
    {
        var load = new LoadAverage(.5, .7, 1);
        var temperatures = new CpuTemperatures(ImmutableDictionary<string, double>.Empty.Add("0", 61), 59);
        var (state, frame) = DashboardState.Empty
            .Record(new CpuClockSample(3400), At(1))
            .Record(new LoadAverageSample(load), At(2))
            .Record(new CpuTemperatureSample(temperatures), At(3))
            .TakeFrame(At(3));

        Assert.Equal(3400, frame.CpuMegahertz);
        Assert.Equal(load, frame.LoadAverage);
        Assert.Equal(temperatures, frame.Temperatures);
        Assert.Equal(61, frame.Temperatures.Hottest);
        Assert.Empty(frame.CpuHistory);

        var cleared = state.Record(new CpuClockSample(null), At(4))
            .Record(new LoadAverageSample(null), At(5))
            .Record(new CpuTemperatureSample(CpuTemperatures.Unavailable), At(6));
        Assert.True(cleared.Changed);
        var (_, next) = cleared.TakeFrame(At(6));
        Assert.Null(next.CpuMegahertz);
        Assert.Null(next.LoadAverage);
        Assert.Null(next.Temperatures.Hottest);
        Assert.Equal(3400, frame.CpuMegahertz);
    }

    [Fact]
    public void Disk_busy_uses_counter_deltas_and_recovers_after_an_idle_counter_reset()
    {
        var first = new VolumeCounters(TimeSpan.FromSeconds(2), "disk", null, null, null, null, null, null,
            IdleTime: TimeSpan.FromSeconds(1));
        var next = first with { IdleTime = TimeSpan.FromSeconds(2.5) };
        var elapsed = TimeSpan.FromSeconds(2);

        Assert.Null(Rates.BusyPercent(first, null, elapsed));
        Assert.Equal(25, Rates.BusyPercent(next, first, elapsed));
        Assert.Null(Rates.BusyPercent(first, next, elapsed));
        Assert.Equal(25, Rates.BusyPercent(next, first, elapsed));
        Assert.Equal(0, Rates.BusyPercent(first with { IdleTime = TimeSpan.FromSeconds(3.01) }, first, elapsed));
        Assert.Equal(75, Rates.BusyPercent(next with { BusyTime = TimeSpan.FromSeconds(1.5) },
            first with { BusyTime = TimeSpan.Zero }, elapsed));
    }

    [Fact]
    public void History_older_than_sixty_seconds_drops_off_and_counts_as_a_change()
    {
        var (state, _) = DashboardState.Empty
            .Record(Memory(10), At(0))
            .Record(Memory(20), At(30))
            .TakeFrame(At(30));

        Assert.Same(state, state.Trim(At(59)));

        var trimmed = state.Trim(At(61));
        Assert.True(trimmed.Changed);
        Assert.Equal(new double?[] { 20 }, trimmed.MemoryHistory.Select(point => point.Value));
    }

    [Fact]
    public void Rows_come_out_in_order_and_forgetting_one_removes_it()
    {
        var state = DashboardState.Empty.Record(Process(30), At(0)).Record(Process(4), At(0)).Record(Process(12), At(0));
        var (taken, frame) = state.TakeFrame(At(0));
        Assert.Equal([4, 12, 30], frame.Processes.Keys);

        var forgotten = taken.ForgetProcess(12);
        Assert.True(forgotten.Changed);
        Assert.Equal([4, 30], forgotten.Processes.Keys);
        Assert.Same(taken, taken.ForgetProcess(99));
    }

    [Fact]
    public void Network_history_records_received_and_sent_side_by_side()
    {
        var state = DashboardState.Empty.Record(new NetworkUsage(100, 20, ImmutableArray<InterfaceUsage>.Empty), At(1));
        Assert.Equal(new double?[] { 100 }, state.ReceivedHistory.Select(point => point.Value));
        Assert.Equal(new double?[] { 20 }, state.SentHistory.Select(point => point.Value));
    }

    [Fact]
    public void Core_samples_expire_independently_of_the_latest_reading()
    {
        var first = new CpuUsage(20, 12, 8, [new("0", 35), new("1", null)]);
        var second = new CpuUsage(40, 35, 5, [new("0", 50), new("1", 30)]);
        var (state, frame) = DashboardState.Empty.Record(first, At(0)).Record(second, At(30)).TakeFrame(At(60));

        Assert.Equal(first.Cores, frame.CpuHistory[0].Usage.Cores);
        var (_, later) = state.TakeFrame(At(61));
        Assert.Equal(second, Assert.Single(later.CpuHistory).Usage);
        Assert.Equal(2, frame.CpuHistory.Length);
    }

    [Fact]
    public void Process_samples_are_bounded_shared_and_removed_with_the_row()
    {
        var state = DashboardState.Empty;
        for (var i = 0; i < 40; i++)
            state = state.Record(Process(10) with { CpuPercent = i }, At(i));

        var (taken, frame) = state.TakeFrame(At(40));
        var (_, next) = taken.Record(Memory(5), At(41)).TakeFrame(At(41));
        Assert.Same(frame.Processes, next.Processes);
        Assert.Same(frame.ProcessHistory, next.ProcessHistory);
        Assert.Equal(Enumerable.Range(10, 30).Select(i => (double?)i),
            frame.ProcessHistory[10].Select(point => point.Value));
        Assert.Empty(taken.ForgetProcess(10).TakeFrame(At(41)).Frame.ProcessHistory);
        var replacement = Process(10) with { StartTime = DateTimeOffset.UnixEpoch, CpuPercent = 2 };
        Assert.Equal(2, Assert.Single(taken.Record(replacement, At(41)).TakeFrame(At(41)).Frame.ProcessHistory[10]).Value);
    }

    [Fact]
    public void Unavailable_count_tracks_updates_and_removals()
    {
        var state = DashboardState.Empty.Record(Process(1), At(0))
            .Record(Process(2) with { WrittenPerSecond = 0 }, At(0))
            .Record(Process(3) with { ThreadCount = 4 }, At(0));
        Assert.Equal(2, state.TakeFrame(At(0)).Frame.UnavailableProcesses);
        state = state.Record(Process(1) with { MemoryBytes = 12 }, At(1));
        Assert.Equal(1, state.TakeFrame(At(1)).Frame.UnavailableProcesses);
        Assert.Equal(0, state.ForgetProcess(3).TakeFrame(At(2)).Frame.UnavailableProcesses);
    }

    [Fact]
    public void Disk_history_combines_known_rates_and_reflects_disappearing_volumes()
    {
        var state = DashboardState.Empty
            .Record(new VolumeUsage("/", null, null, null, 12, 5, null), At(0))
            .Record(new VolumeUsage("/home", null, null, null, 8, null, null), At(0.5));
        var point = Assert.Single(state.TakeFrame(At(1)).Frame.DiskHistory);
        Assert.Equal(new DiskPoint(At(0.5), 20, 5), point);

        state = state.ForgetVolume("/", At(30));
        var (_, later) = state.TakeFrame(At(61));
        Assert.Equal(new DiskPoint(At(30), 8, null), Assert.Single(later.DiskHistory));
        Assert.Equal(new DiskPoint(At(62), null, null),
            state.ForgetVolume("/home", At(62)).TakeFrame(At(62)).Frame.DiskHistory[^1]);
    }
}
