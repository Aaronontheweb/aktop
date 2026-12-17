using Akka.Actor;
using Akka.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop;

internal static class MonitorHost
{
    public static IHost Build(Action<DashboardFrame, IActorRef> postFrame)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddAkka("monitor", akka => Configure(akka, ReaderSet.Select(), new PollingOptions(), postFrame));
        return builder.Build();
    }

    public static void Configure(AkkaConfigurationBuilder akka, ReaderSet readers, PollingOptions options,
        Action<DashboardFrame, IActorRef> postFrame)
    {
        akka.WithActors((system, _) =>
        {
            var dashboard = system.ActorOf(Props.Create<Dashboard>(options.Frame, postFrame), "dashboard");
            system.ActorOf(Props.Create<SamplersSupervisor>(readers, dashboard, options), "samplers");
        });
    }
}
