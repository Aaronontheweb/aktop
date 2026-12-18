using Akka.Actor;
using Akka.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop;

internal static class MonitorHost
{
    public static IHost Build(ReaderSet readers)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddAkka("monitor", akka =>
        {
            // The fastest sampler polls once a second. Group nearby deadlines to reduce worker wakeups.
            akka.AddHocon("akka.scheduler.tick-duration = 100ms", HoconAddMode.Prepend);
            akka.AddHocon(AkkaLogging.Hocon(Environment.GetEnvironmentVariable(AkkaLogging.Variable)), HoconAddMode.Prepend);
            Configure(akka, readers, new PollingOptions());
        });
        return builder.Build();
    }

    public static void Configure(AkkaConfigurationBuilder akka, ReaderSet readers, PollingOptions options)
    {
        akka.WithActors((system, registry) =>
        {
            var dashboard = system.ActorOf(Props.Create<Dashboard>(options.Frame), "dashboard");
            registry.Register<Dashboard>(dashboard);
            var samplers = system.ActorOf(Props.Create<SamplersSupervisor>(readers, dashboard, options), "samplers");
            registry.Register<SamplersSupervisor>(samplers);
        });
    }
}
