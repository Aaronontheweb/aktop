using System.Collections.Concurrent;
using System.Diagnostics;
using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit;
using Aktop.Actors;
using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

public sealed class MonitorSpecs(ITestOutputHelper output) : Akka.Hosting.TestKit.TestKit(output: output)
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    // xunit v3 cancels this when a test times out or the run stops, so waits end promptly.
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static readonly PollingOptions Fast = new()
    {
        Cpu = Poll, Memory = Poll, Network = Poll, Volume = Poll, Process = Poll,
        ScanVolumes = Poll, ScanProcesses = Poll, Frame = FrameInterval
    };

    private readonly FakeReaders _readers = new();

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider) =>
        MonitorHost.Configure(builder, _readers.All, Fast);

    protected override Task BeforeTestStart()
    {
        ActorRegistry.Get<Dashboard>().Tell(WindowReady.Instance, TestActor);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Cpu_restarts_and_resumes_polling_with_the_dashboard_history_intact()
    {
        var count = 0;
        _readers.Cpu = () =>
        {
            var n = (ulong)Interlocked.Increment(ref count);
            return new CpuCounters(new CpuTime(n * 25, n * 100), []);
        };
        await NextFrame(frame => frame.Cpu?.TotalPercent == 25);

        var cpu = await Resolve("/user/samplers/cpu");
        var failed = 0;
        await EventFilter.Exception<InvalidOperationException>("cpu read failed").ExpectOneAsync(async () =>
        {
            _readers.Cpu = () => Interlocked.Exchange(ref failed, 1) == 0
                ? throw new InvalidOperationException("cpu read failed")
                : new CpuCounters(new CpuTime(900, 1000), [new CoreTime("restarted", default)]);

            var frame = await NextFrame(frame => frame.Cpu?.Cores.Any(core => core.Id == "restarted") == true);
            Assert.Null(frame.Cpu!.TotalPercent);
            Assert.Contains(frame.CpuHistory, point => point.Usage.TotalPercent == 25);
        }, cancellationToken: Cancel);

        _readers.Cpu = () => new CpuCounters(new CpuTime(950, 1100), []);
        // The first reading after this step gets a rate. History also catches it if
        // another CPU reading arrives before the dashboard sends the next frame.
        await NextFrame(frame => frame.CpuHistory.Any(point => point.Usage.TotalPercent == 50));
        Assert.Equal(cpu, await Resolve("/user/samplers/cpu"));
    }

    [Fact]
    public async Task An_exiting_process_stops_itself_and_its_row_is_removed()
    {
        _readers.Process = _ => FakeReaders.ProcessSample(1, FakeReaders.Start, "worker", 0) with { ParentPid = 7 };
        _readers.ProcessList = () => [42];
        var frame = await NextFrame(frame => frame.Processes.ContainsKey(42));
        Assert.Equal(7, frame.Processes[42].ParentPid);

        var process = await Resolve("/user/samplers/processes/42");
        var watcher = CreateTestProbe();
        watcher.Watch(process);

        // Leave the PID listed until after the actor has read it. Only the item read
        // tells the child that it is gone.
        _readers.Process = _ =>
        {
            _readers.ProcessList = () => [];
            return Gone.Instance;
        };
        await watcher.ExpectTerminatedAsync(process, Wait, cancellationToken: Cancel);
        await NextFrame(frame => frame.Processes.IsEmpty);
    }

    [Fact]
    public async Task A_process_created_after_a_refresh_change_inherits_the_scaled_interval()
    {
        var change = new SetRefreshInterval(TimeSpan.FromSeconds(5));
        ActorRegistry.Get<SamplersSupervisor>().Tell(change, TestActor);
        await AwaitAssertAsync(async () =>
        {
            var scanner = await Resolve("/user/samplers/processes");
            var setting = await scanner.Ask<SetRefreshInterval>(GetRefreshInterval.Instance, Wait, Cancel);
            Assert.Equal(change, setting);
        }, Wait, cancellationToken: Cancel);

        var reads = CreateTestProbe();
        _readers.Process = _ =>
        {
            var now = Stopwatch.GetTimestamp();
            reads.Ref.Tell(now);
            return FakeReaders.ProcessSample(1, FakeReaders.Start, "worker", 0);
        };
        _readers.ProcessList = () => [45];

        var first = await reads.ExpectMsgAsync<long>(Wait, cancellationToken: Cancel);
        var second = await reads.ExpectMsgAsync<long>(Wait, cancellationToken: Cancel);
        var process = await Resolve("/user/samplers/processes/45");
        Assert.Equal(change, await process.Ask<SetRefreshInterval>(GetRefreshInterval.Instance, Wait, Cancel));
        // The first read can start late on a cold run while the timer started on time, so the gap
        // can fall a little short of the interval. Half of it still rules out the unscaled interval.
        Assert.True(Stopwatch.GetElapsedTime(first, second) >= change.Scale(Fast.Process) / 2);
    }

    [Theory]
    [InlineData("alice", "/bin/worker --queue jobs", "bob", "/bin/helper")]
    [InlineData(null, null, "bob", "/bin/helper")]
    [InlineData("alice", "/bin/worker --queue jobs", null, null)]
    public async Task A_process_actor_keeps_its_identity_until_the_name_changes(
        string? owner, string? commandLine, string? newOwner, string? newCommandLine)
    {
        var reads = 0;
        var identityReads = new ConcurrentQueue<int>();
        var readers = new FakeReaders
        {
            Process = _ =>
            {
                reads++;
                return reads <= 3
                    ? FakeReaders.ProcessSample(reads, FakeReaders.Start, "worker", 0) with { Owner = owner }
                    : FakeReaders.ProcessSample(reads, FakeReaders.Start, "helper", 0) with { Owner = newOwner };
            },
            CommandLine = _ =>
            {
                identityReads.Enqueue(reads);
                return reads <= 3 ? commandLine : newCommandLine;
            }
        };
        var readings = CreateTestProbe();
        Sys.ActorOf(Props.Create<ProcessSampler>(readers, 42, readings.Ref, Poll, SetRefreshInterval.Default));

        for (var i = 0; i < 6; i++)
        {
            var row = await readings.ExpectMsgAsync<ProcessUsage>(Wait, cancellationToken: Cancel);
            Assert.Equal(i < 3 ? ("worker", owner, commandLine) : ("helper", newOwner, newCommandLine),
                (row.Name, row.Owner, row.CommandLine));
        }

        // Read 4 sees the new name, then read 5 refreshes the identity before reporting it.
        Assert.Equal([1, 5], identityReads.ToArray());
    }

    [Fact]
    public async Task A_reused_pid_gets_a_new_actor_with_a_fresh_baseline()
    {
        var oldReads = 0;
        _readers.Process = _ =>
        {
            var n = Interlocked.Increment(ref oldReads);
            return FakeReaders.ProcessSample(n, FakeReaders.Start, "old", n / 2d);
        };
        _readers.ProcessList = () => [42];
        await NextFrame(frame => frame.Processes.Values.Any(row => row.CpuPercent == 50));

        var original = await Resolve("/user/samplers/processes/42");
        var watcher = CreateTestProbe();
        watcher.Watch(original);
        var newStart = FakeReaders.Start.AddMinutes(1);
        _readers.Process = _ => FakeReaders.ProcessSample(100, newStart, "replacement", 80, 1000);

        await watcher.ExpectTerminatedAsync(original, Wait, cancellationToken: Cancel);
        var row = Assert.Single((await NextFrame(frame => frame.Processes.Values.Any(row => row.StartTime == newStart))).Processes.Values);
        Assert.Null(row.CpuPercent);
        Assert.Null(row.ReadPerSecond);
        Assert.NotEqual(original, await Resolve("/user/samplers/processes/42"));

        // A single advancing sample establishes the replacement's rate. Keep
        // advancing on later reads so a frame can observe it at any poll boundary.
        var newReads = 0;
        _readers.Process = _ =>
        {
            var n = Interlocked.Increment(ref newReads);
            return FakeReaders.ProcessSample(100 + n, newStart, "replacement", 80 + n / 4d, 1000 + (ulong)n * 60);
        };
        await NextFrame(frame => frame.Processes.Values.Any(row => row.CpuPercent == 25 && row.ReadPerSecond == 60));
    }

    [Fact]
    public async Task Denied_access_keeps_the_actor_and_reports_missing_metrics()
    {
        _readers.Process = _ => FakeReaders.ProcessSample(1, FakeReaders.Start, "worker", 0);
        _readers.ProcessList = () => [42];
        await NextFrame(frame => frame.Processes.Values.Any(row => row.Name == "worker"));
        var process = await Resolve("/user/samplers/processes/42");

        var errors = CreateTestProbe();
        Sys.EventStream.Subscribe(errors.Ref, typeof(Error));
        _readers.Process = _ => FakeReaders.ProcessSample(2, null, null, null);
        var row = Assert.Single((await NextFrame(frame => frame.Processes.Values.Any(row => row.Name is null))).Processes.Values);
        Assert.Null(row.CpuPercent);
        Assert.Null(row.MemoryBytes);
        Assert.Null(row.ReadPerSecond);
        Assert.Null(row.Owner);
        Assert.Null(row.ThreadCount);

        _readers.Process = _ => FakeReaders.ProcessSample(3, FakeReaders.Start, "recovered", 1);
        await NextFrame(frame => frame.Processes.Values.Any(row => row.Name == "recovered"));
        Assert.Equal(process, await Resolve("/user/samplers/processes/42"));
        await errors.ExpectNoMsgAsync(Poll * 3, cancellationToken: Cancel);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failing_process_or_volume_restarts_without_resetting_its_siblings(bool processes)
    {
        var readers = new FakeReaders();
        var readings = CreateTestProbe();
        var healthyReads = 0;
        var failingReads = 0;
        var failNext = 0;
        var checkSibling = 0;
        if (processes)
        {
            readers.ProcessList = () => [1, 2];
            readers.Process = pid =>
            {
                var n = Read(pid == 1);
                return FakeReaders.ProcessSample(n, FakeReaders.Start, Label(pid == 1), n / 2d, (ulong)n * 50);
            };
            Sys.ActorOf(Props.Create<ProcessScanner>(readers, readings.Ref, Fast));
        }
        else
        {
            readers.VolumeList = () => ["one", "two"];
            readers.Volume = id =>
            {
                var n = Read(id == "one");
                return new VolumeCounters(TimeSpan.FromSeconds(n), id, Label(id == "one"), null, null,
                    (ulong)n * 50, null, null);
            };
            Sys.ActorOf(Props.Create<VolumeScanner>(readers, readings.Ref, Fast));
        }

        await readings.FishForMessageAsync(message => Row(message) is ("healthy", 50), Wait, cancellationToken: Cancel);
        await readings.FishForMessageAsync(message => Row(message) is ("failing", 50), Wait, cancellationToken: Cancel);
        await EventFilter.Exception<InvalidOperationException>("item read failed").ExpectOneAsync(async () =>
        {
            Volatile.Write(ref failNext, 1);
            await readings.FishForMessageAsync(message =>
            {
                var (name, rate) = Row(message);
                if (name == "healthy")
                    Assert.Equal(50, rate);
                return name == "restarted" && rate is null;
            }, Wait);

            Volatile.Write(ref checkSibling, 1);
            await readings.FishForMessageAsync(message =>
            {
                var (name, rate) = Row(message);
                if (name is "healthy" or "checked")
                    Assert.Equal(50, rate);
                return name == "checked";
            }, Wait);
        }, cancellationToken: Cancel);

        int Read(bool failing)
        {
            if (!failing)
                return Interlocked.Increment(ref healthyReads);
            if (Interlocked.CompareExchange(ref failNext, 2, 1) == 1)
                throw new InvalidOperationException("item read failed");
            return Interlocked.Increment(ref failingReads);
        }

        string Label(bool failing) => failing
            ? Volatile.Read(ref failNext) == 2 ? "restarted" : "failing"
            : Volatile.Read(ref checkSibling) == 1 ? "checked" : "healthy";

        static (string? Name, double? Rate) Row(object message) => message switch
        {
            ProcessUsage row => (row.Name, row.ReadPerSecond),
            VolumeUsage row => (row.Name, row.ReadPerSecond),
            _ => default
        };
    }

    [Fact]
    public async Task Cpu_and_network_rates_use_counter_deltas_and_discard_resets()
    {
        var readers = new FakeReaders();
        var cpu = CreateTestProbe();
        var network = CreateTestProbe();
        var cpuReads = 0;
        var networkReads = 0;
        readers.Cpu = () => Interlocked.Increment(ref cpuReads) switch
        {
            1 => new CpuCounters(new CpuTime(100, 400), [new CoreTime("0", new CpuTime(50, 200))]),
            2 => new CpuCounters(new CpuTime(160, 600), [new CoreTime("0", new CpuTime(100, 300))]),
            _ => new CpuCounters(new CpuTime(0, 10), [new CoreTime("0", new CpuTime(0, 5))])
        };
        readers.Network = () => Interlocked.Increment(ref networkReads) switch
        {
            1 => new NetworkCounters(TimeSpan.FromSeconds(1), [new("eth", 100, 40), new("wifi", 30, 60)]),
            2 => new NetworkCounters(TimeSpan.FromSeconds(3), [new("wifi", 50, 100), new("eth", 300, 100)]),
            _ => new NetworkCounters(TimeSpan.FromSeconds(5), [new("eth", 0, 120)])
        };

        Sys.ActorOf(Props.Create<CpuSampler>(readers, cpu.Ref, Poll));
        Sys.ActorOf(Props.Create<NetworkSampler>(readers, network.Ref, Poll));

        Assert.Null((await cpu.ExpectMsgAsync<CpuUsage>(Wait, cancellationToken: Cancel)).TotalPercent);
        var cpuRate = await cpu.ExpectMsgAsync<CpuUsage>(Wait, cancellationToken: Cancel);
        Assert.Equal(30, cpuRate.TotalPercent);
        Assert.Equal(50, Assert.Single(cpuRate.Cores).Percent);
        var resetCpu = await cpu.ExpectMsgAsync<CpuUsage>(Wait, cancellationToken: Cancel);
        Assert.Null(resetCpu.TotalPercent);
        Assert.Null(Assert.Single(resetCpu.Cores).Percent);

        Assert.Null((await network.ExpectMsgAsync<NetworkUsage>(Wait, cancellationToken: Cancel)).ReceivedPerSecond);
        var networkRate = await network.ExpectMsgAsync<NetworkUsage>(Wait, cancellationToken: Cancel);
        Assert.Equal(110, networkRate.ReceivedPerSecond);
        Assert.Equal(50, networkRate.SentPerSecond);
        Assert.Equal(new InterfaceUsage("eth", 100, 30), networkRate.Interfaces.Single(row => row.Id == "eth"));
        var resetNetwork = await network.ExpectMsgAsync<NetworkUsage>(Wait, cancellationToken: Cancel);
        Assert.Null(resetNetwork.ReceivedPerSecond);
        Assert.Equal(new InterfaceUsage("eth", null, 10), Assert.Single(resetNetwork.Interfaces));
    }

    [Fact]
    public async Task Cpu_splits_busy_time_into_user_and_system_and_leaves_loopback_out_of_network_totals()
    {
        var readers = new FakeReaders();
        var cpu = CreateTestProbe();
        var network = CreateTestProbe();
        var cpuReads = 0;
        var networkReads = 0;
        readers.Cpu = () => Interlocked.Increment(ref cpuReads) == 1
            ? new CpuCounters(new CpuTime(100, 400, 60, 40), [])
            : new CpuCounters(new CpuTime(200, 600, 130, 70), []);
        readers.Network = () => Interlocked.Increment(ref networkReads) == 1
            ? new NetworkCounters(TimeSpan.FromSeconds(1), [new("lo", 0, 0, IsLoopback: true), new("eth", 0, 0, 3, 1)])
            : new NetworkCounters(TimeSpan.FromSeconds(2), [new("lo", 500, 500, IsLoopback: true), new("eth", 100, 20, 4, 1)]);

        Sys.ActorOf(Props.Create<CpuSampler>(readers, cpu.Ref, Poll));
        Sys.ActorOf(Props.Create<NetworkSampler>(readers, network.Ref, Poll));

        await cpu.ExpectMsgAsync<CpuUsage>(Wait, cancellationToken: Cancel);
        var split = await cpu.ExpectMsgAsync<CpuUsage>(Wait, cancellationToken: Cancel);
        Assert.Equal(50, split.TotalPercent);
        Assert.Equal(35, split.UserPercent);
        Assert.Equal(15, split.SystemPercent);

        await network.ExpectMsgAsync<NetworkUsage>(Wait, cancellationToken: Cancel);
        var totals = await network.ExpectMsgAsync<NetworkUsage>(Wait, cancellationToken: Cancel);
        Assert.Equal(100, totals.ReceivedPerSecond);
        Assert.Equal(20, totals.SentPerSecond);
        var eth = totals.Interfaces.Single(row => row.Id == "eth");
        Assert.Equal((4UL, 1UL), (eth.Errors!.Value, eth.Drops!.Value));
    }

    [Fact]
    public async Task The_next_frame_waits_for_its_ack_and_contains_the_latest_values()
    {
        var ui = CreateTestProbe();
        var dashboard = Sys.ActorOf(Props.Create<Dashboard>(FrameInterval));
        ui.Send(dashboard, WindowReady.Instance);
        ui.Send(dashboard, new MemorySample(new MemoryReading(10, 100, null, null)));
        var first = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);
        Assert.Equal(10UL, first.Memory!.UsedBytes);

        ui.Send(dashboard, new MemorySample(new MemoryReading(20, 100, null, null)));
        ui.Send(dashboard, new MemorySample(new MemoryReading(30, 100, null, null)));
        ui.Send(dashboard, new FrameApplied(first.Sequence - 1));
        await ui.ExpectNoMsgAsync(FrameInterval * 5, cancellationToken: Cancel);

        ui.Send(dashboard, new FrameApplied(first.Sequence));
        var second = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);
        Assert.Equal(first.Sequence + 1, second.Sequence);
        Assert.Equal(30UL, second.Memory!.UsedBytes);
        Assert.Equal(new double?[] { 10, 20, 30 }, second.MemoryHistory.Select(point => point.Value));
        ui.Send(dashboard, new FrameApplied(second.Sequence));
        await ui.ExpectNoMsgAsync(FrameInterval * 5, cancellationToken: Cancel);
    }

    [Fact]
    public async Task Frames_follow_the_refresh_interval_the_user_picks()
    {
        var ui = CreateTestProbe();
        var dashboard = Sys.ActorOf(Props.Create<Dashboard>(FrameInterval));
        ui.Send(dashboard, WindowReady.Instance);
        var first = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);

        // A 10 s refresh scales the 20 ms baseline to 200 ms between frames.
        ui.Send(dashboard, new RefreshChanged(new SetRefreshInterval(TimeSpan.FromSeconds(10))));
        ui.Send(dashboard, new FrameApplied(first.Sequence));
        ui.Send(dashboard, new MemorySample(new MemoryReading(10, 100, null, null)));
        await ui.ExpectNoMsgAsync(FrameInterval * 5, cancellationToken: Cancel);
        var slower = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);
        Assert.Equal(first.Sequence + 1, slower.Sequence);
    }

    [Fact]
    public async Task A_hidden_window_gets_no_frames_but_history_keeps_growing_until_it_is_shown()
    {
        var ui = CreateTestProbe();
        var dashboard = Sys.ActorOf(Props.Create<Dashboard>(FrameInterval));
        ui.Send(dashboard, WindowReady.Instance);
        ui.Send(dashboard, new MemorySample(new MemoryReading(10, 100, null, null)));
        var first = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);

        ui.Send(dashboard, WindowHidden.Instance);
        ui.Send(dashboard, new FrameApplied(first.Sequence));
        ui.Send(dashboard, new MemorySample(new MemoryReading(20, 100, null, null)));
        ui.Send(dashboard, new MemorySample(new MemoryReading(30, 100, null, null)));
        await ui.ExpectNoMsgAsync(FrameInterval * 5, cancellationToken: Cancel);

        ui.Send(dashboard, WindowShown.Instance);
        var shown = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);
        Assert.Equal(first.Sequence + 1, shown.Sequence);
        Assert.Equal(new double?[] { 10, 20, 30 }, shown.MemoryHistory.Select(point => point.Value));
    }

    [Fact]
    public async Task A_restarted_window_gets_a_new_frame_even_while_one_is_unacknowledged()
    {
        var ui = CreateTestProbe();
        var dashboard = Sys.ActorOf(Props.Create<Dashboard>(FrameInterval));
        ui.Send(dashboard, WindowReady.Instance);
        var lost = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);

        // No ack for the first frame: the window actor restarted and says it is ready again.
        ui.Send(dashboard, WindowReady.Instance);
        var next = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);
        Assert.Equal(lost.Sequence + 1, next.Sequence);
    }

    [Fact]
    public async Task The_dashboard_waits_for_the_window_before_sending_its_first_frame()
    {
        var ui = CreateTestProbe();
        var dashboard = Sys.ActorOf(Props.Create<Dashboard>(FrameInterval));
        ui.Send(dashboard, new MemorySample(new MemoryReading(10, 100, null, null)));
        await ui.ExpectNoMsgAsync(FrameInterval * 5, cancellationToken: Cancel);

        ui.Send(dashboard, WindowReady.Instance);
        var first = await ui.ExpectMsgAsync<DashboardFrame>(Wait, cancellationToken: Cancel);
        Assert.Equal(1, first.Sequence);
        Assert.Equal(10UL, first.Memory!.UsedBytes);
    }

    [Fact]
    public async Task The_window_applies_the_frame_on_its_context_thread_and_acknowledges_it()
    {
        var dashboard = CreateTestProbe();
        var watcher = CreateTestProbe();
        using var callbacks = new BlockingCollection<Action>();
        var created = new TaskCompletionSource<(IActorRef Actor, int ThreadId)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = Task.Factory.StartNew(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new SingleThreadContext(callbacks));
            var window = Sys.ActorOf(WindowActor.CreateProps(new ProbeView(dashboard.Ref), dashboard.Ref));
            created.SetResult((window, Environment.CurrentManagedThreadId));

            foreach (var callback in callbacks.GetConsumingEnumerable())
                callback();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            var (window, threadId) = await created.Task.WaitAsync(Wait, cancellationToken: Cancel);
            try
            {
                await dashboard.ExpectMsgAsync<WindowReady>(Wait, cancellationToken: Cancel);
                Assert.Equal(window, dashboard.LastSender);

                var frame = new DashboardFrame { Sequence = 42 };
                dashboard.Send(window, frame);
                Assert.Equal(new AppliedFrame(frame, threadId), await dashboard.ExpectMsgAsync<AppliedFrame>(Wait, cancellationToken: Cancel));
                Assert.Equal(new FrameApplied(frame.Sequence), await dashboard.ExpectMsgAsync<FrameApplied>(Wait, cancellationToken: Cancel));
                Assert.Equal(window, dashboard.LastSender);
            }
            finally
            {
                watcher.Watch(window);
                Sys.Stop(window);
                await watcher.ExpectTerminatedAsync(window, Wait, cancellationToken: Cancel);
            }
        }
        finally
        {
            callbacks.CompleteAdding();
            await ui.WaitAsync(Wait, cancellationToken: Cancel);
        }
    }

    private sealed record AppliedFrame(DashboardFrame Frame, int ThreadId);

    private sealed class ProbeView(IActorRef probe) : IDashboardView
    {
        public void Apply(DashboardFrame frame) => probe.Tell(new AppliedFrame(frame, Environment.CurrentManagedThreadId));
    }

    private sealed class SingleThreadContext(BlockingCollection<Action> callbacks) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callbacks.Add(() => callback(state));
    }

    private async Task<DashboardFrame> NextFrame(Func<DashboardFrame, bool> matches)
    {
        var started = Stopwatch.GetTimestamp();
        var remaining = Wait;
        while (remaining > TimeSpan.Zero)
        {
            var frame = await ExpectMsgAsync<DashboardFrame>(remaining);
            LastSender.Tell(new FrameApplied(frame.Sequence), TestActor);
            if (matches(frame))
                return frame;
            remaining = Wait - Stopwatch.GetElapsedTime(started);
        }

        throw new TimeoutException("The expected dashboard frame did not arrive.");
    }

    private Task<IActorRef> Resolve(string path) => Sys.ActorSelection(path).ResolveOne(Wait);
}
