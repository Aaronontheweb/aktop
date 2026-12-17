using Akka.Actor;
using Akka.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop;

internal static class MonitorHost
{
    public static IHost Build()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddAkka("monitor", akka => Configure(akka, ReaderSet.Select(), new PollingOptions()));
        return builder.Build();
    }

    public static void Configure(AkkaConfigurationBuilder akka, ReaderSet readers, PollingOptions options)
    {
        akka.WithActors((system, registry) =>
        {
            var dashboard = system.ActorOf(Props.Create<Dashboard>(options.Frame), "dashboard");
            registry.Register<Dashboard>(dashboard);
            system.ActorOf(Props.Create<SamplersSupervisor>(readers, dashboard, options), "samplers");
        });
    }
}
