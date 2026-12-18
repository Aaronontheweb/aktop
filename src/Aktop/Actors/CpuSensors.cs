using Akka.Actor;
using Aktop.Readers;

namespace Aktop.Actors;

internal sealed record CpuClockSample(double? Megahertz) : SamplerReading;
internal sealed record LoadAverageSample(LoadAverage? Reading) : SamplerReading;
internal sealed record CpuTemperatureSample(CpuTemperatures Reading) : SamplerReading;

internal sealed class CpuClockSampler(ICpuClockReader reader, IActorRef dashboard, TimeSpan interval) : PollingActor(interval)
{
    protected override bool Read()
    {
        dashboard.Tell(new CpuClockSample(reader.ReadMegahertz()));
        return true;
    }
}

internal sealed class LoadAverageSampler(ILoadAverageReader reader, IActorRef dashboard, TimeSpan interval) : PollingActor(interval)
{
    protected override bool Read()
    {
        dashboard.Tell(new LoadAverageSample(reader.ReadLoadAverage()));
        return true;
    }
}

internal sealed class CpuTemperatureSampler(ICpuTemperatureReader reader, IActorRef dashboard, TimeSpan interval) : PollingActor(interval)
{
    protected override bool Read()
    {
        dashboard.Tell(new CpuTemperatureSample(reader.ReadTemperatures()));
        return true;
    }
}
