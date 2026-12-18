using System.Globalization;
using System.Text;
using Akka.Actor;
using Aktop.Readers;

namespace Aktop.Actors;

// None of these actors overrides SupervisorStrategy. Akka's default already restarts
// a child that throws, and stops a child that fails while it is starting.
internal sealed class SamplersSupervisor : ReceiveActor
{
    private SetRefreshInterval _refresh = SetRefreshInterval.Default;

    public SamplersSupervisor(ReaderSet readers, IActorRef dashboard, PollingOptions options)
    {
        Receive<SetRefreshInterval>(change =>
        {
            _refresh = change;
            foreach (var child in Context.GetChildren())
                child.Tell(change, Self);
        });
        Receive<GetRefreshInterval>(_ => Sender.Tell(_refresh, Self));

        Context.ActorOf(Props.Create<CpuSampler>(readers.Cpu, dashboard, options.Cpu), "cpu");
        Context.ActorOf(Props.Create<CpuClockSampler>(readers.CpuClock, dashboard, options.CpuSensors), "cpu-clock");
        Context.ActorOf(Props.Create<LoadAverageSampler>(readers.LoadAverage, dashboard, options.CpuSensors), "load-average");
        Context.ActorOf(Props.Create<CpuTemperatureSampler>(readers.CpuTemperature, dashboard, options.CpuSensors), "cpu-temperature");
        Context.ActorOf(Props.Create<BatterySampler>(readers.Battery, dashboard, options), "battery");
        Context.ActorOf(Props.Create<MemorySampler>(readers.Memory, dashboard, options.Memory), "memory");
        Context.ActorOf(Props.Create<NetworkSampler>(readers.Network, dashboard, options.Network), "network");
        Context.ActorOf(Props.Create<VolumeScanner>(readers.Volumes, dashboard, options), "disks");
        Context.ActorOf(Props.Create<ProcessScanner>(readers.Processes, dashboard, options), "processes");
    }
}

internal sealed class VolumeScanner(IVolumeReader reader, IActorRef dashboard, PollingOptions options)
    : PollingActor(options.ScanVolumes)
{
    protected override bool Read()
    {
        foreach (var id in reader.ListVolumes())
        {
            // Volume identifiers may contain any path character, including slashes.
            var name = "volume-" + Convert.ToHexString(Encoding.UTF8.GetBytes(id));
            if (Context.Child(name).IsNobody())
                Context.ActorOf(Props.Create<VolumeSampler>(reader, id, dashboard, options.Volume, Refresh), name);
        }
        return true;
    }

    // By default a restarting actor stops its children. A failed listing says nothing
    // about the volumes already being read, so keep them.
    protected override void PreRestart(Exception reason, object message) => PostStop();
}

internal sealed class ProcessScanner(IProcessReader reader, IActorRef dashboard, PollingOptions options)
    : PollingActor(options.ScanProcesses)
{
    protected override bool Read()
    {
        foreach (var pid in reader.ListProcesses())
        {
            var name = pid.ToString(CultureInfo.InvariantCulture);
            if (Context.Child(name).IsNobody())
                Context.ActorOf(Props.Create<ProcessSampler>(reader, pid, dashboard, options.Process, Refresh), name);
        }
        return true;
    }

    // Keep the process actors when the listing fails, as VolumeScanner does.
    protected override void PreRestart(Exception reason, object message) => PostStop();
}
