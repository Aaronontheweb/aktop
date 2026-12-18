using Akka.Actor;
using Aktop.Readers;

namespace Aktop.Actors;

internal sealed record BatterySample(BatteryReadResult Reading) : SamplerReading;

internal sealed class BatterySampler(IBatteryReader reader, IActorRef dashboard, PollingOptions options)
    : PollingActor(options.Battery)
{
    private bool _absent;

    protected override TimeSpan PollInterval => _absent ? Refresh.Scale(options.NoBattery) : base.PollInterval;

    protected override bool Read()
    {
        var result = reader.ReadBattery();
        _absent = result switch
        {
            NoBattery => true,
            BatteryReading or Unavailable => false
        };
        dashboard.Tell(new BatterySample(result));
        return true;
    }
}
