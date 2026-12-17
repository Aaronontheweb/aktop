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
        Assert.Equal([4, 12, 30], frame.Processes.Select(row => row.Pid));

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
}
