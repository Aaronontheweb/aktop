using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Configs;
using Aktop.Actors;
using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

public sealed class BatterySamplerSpecs(ITestOutputHelper output) : Akka.Hosting.TestKit.TestKit(output: output)
{
    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider) =>
        builder.AddHocon(TestConfigs.TestSchedulerConfig, HoconAddMode.Prepend);

    [Fact]
    public async Task A_battery_hot_plug_switches_from_60_to_10_seconds_and_refresh_scales_both()
    {
        var scheduler = Assert.IsType<TestScheduler>(Sys.Scheduler);
        var dashboard = CreateTestProbe();
        var readers = new FakeReaders();
        var sampler = Sys.ActorOf(Props.Create<BatterySampler>(readers, dashboard.Ref, new PollingOptions()));
        var cancel = TestContext.Current.CancellationToken;
        var wait = TimeSpan.FromSeconds(5);

        // The reply confirms that PreStart or the last poll has scheduled its next timer.
        Task<SetRefreshInterval> Refresh() => sampler.Ask<SetRefreshInterval>(GetRefreshInterval.Instance, wait, cancel);
        async Task PollAfter(int seconds, BatteryReadResult expected)
        {
            await Refresh();
            scheduler.Advance(TimeSpan.FromSeconds(seconds - 1));
            await dashboard.ExpectNoMsgAsync(TimeSpan.FromMilliseconds(100), cancellationToken: cancel);
            scheduler.Advance(TimeSpan.FromSeconds(1));
            var sample = await dashboard.ExpectMsgAsync<BatterySample>(wait, cancellationToken: cancel);
            Assert.Equal(expected, sample.Reading);
        }

        await PollAfter(10, NoBattery.Instance);
        var change = new SetRefreshInterval(TimeSpan.FromMilliseconds(500));
        dashboard.Send(sampler, change);
        dashboard.Send(sampler, GetRefreshInterval.Instance);
        Assert.Equal(change, await dashboard.ExpectMsgAsync<SetRefreshInterval>(wait, cancellationToken: cancel));
        await PollAfter(30, NoBattery.Instance);

        var battery = new BatteryReading(82, BatteryState.Discharging, false);
        readers.Battery = () => battery;
        await PollAfter(30, battery);
        await PollAfter(5, battery);
    }
}
