using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop.Tests.Window;

internal static class ExampleFrame
{
    private const ulong Gb = 1_000_000_000;
    private const ulong Mb = 1_000_000;

    public static DashboardFrame Create(int coreCount = 12)
    {
        var random = new Random(11);
        var state = DashboardState.Empty;
        var coreUse = new double[coreCount];
        string[] names = ["dotnet", "rider", "firefox", "postgres", "gnome-shell", "code", "dockerd",
            "slack", "node", "containerd", "pipewire", "Xwayland", "redis-server", "nginx"];
        string[] commands = ["dotnet run --project src/Aktop", "/opt/rider/bin/rider /work/aktop",
            "firefox --new-window", "/usr/bin/postgres -D /var/lib/postgresql/data",
            "gnome-shell --wayland", "/usr/share/code/code --type=renderer", "/usr/bin/dockerd -H fd://",
            "/usr/lib/slack/slack --ozone-platform=wayland", "/usr/bin/node server.js", "/usr/bin/containerd",
            "/usr/bin/pipewire", "/usr/bin/Xwayland :0 -rootless", "/usr/bin/redis-server 127.0.0.1:6379",
            "nginx: worker process"];
        for (var second = 0; second <= 60; second++)
        {
            var timestamp = second * Stopwatch.Frequency;
            var cores = ImmutableArray.CreateBuilder<CoreUsage>(coreUse.Length);
            for (var i = 0; i < coreUse.Length; i++)
            {
                var active = Math.Sin(second * .13 + i * 1.3) > -.12;
                var target = active ? 35 + random.NextDouble() * 57 : random.NextDouble() * 12;
                coreUse[i] += (target - coreUse[i]) * .62;
                cores.Add(new CoreUsage(i.ToString(), coreUse[i]));
            }
            var total = coreUse.Average();
            var memory = (ulong)(14.3 * Gb + (random.NextDouble() - .5) * 220 * Mb);
            var received = (8 + random.NextDouble() * 7) * Mb;
            var sent = (1 + random.NextDouble() * 3) * Mb;
            var read = (32 + random.NextDouble() * 26) * Mb;
            var write = (10 + random.NextDouble() * 13) * Mb;
            state = state.Record(new CpuUsage(total, total * .8, total * .2, cores.MoveToImmutable()), timestamp)
                .Record(new MemorySample(new(memory, 32 * Gb, 7_120 * Mb, 8 * Gb, 32 * Gb - memory, 9_800 * Mb, 4_200 * Mb)), timestamp)
                .Record(new NetworkUsage(received, sent,
                    [new("enp5s0", received * .92, sent * .9, 0, 0), new("wlp6s0", received * .08, sent * .1, 0, 12),
                        new("docker0", 0, 0, 0, 0)]), timestamp)
                .Record(new VolumeUsage("/", "/", 612 * Gb, 1000 * Gb, read * .8, write * .8, 23), timestamp)
                .Record(new VolumeUsage("/home", "/home", 760 * Gb, 2000 * Gb, read * .2, write * .2, 4), timestamp)
                .Record(new VolumeUsage("/mnt/backup", "/mnt/backup", 3300 * Gb, 4000 * Gb, null, null, null), timestamp);

            if (second % 2 != 0)
                continue;
            for (var i = 0; i < 388; i++)
            {
                var active = i < names.Length;
                var pid = i == 0 ? 2417 : 800 + i * 83;
                var owner = i switch { 3 => "postgres", 6 or 9 => "root", < 14 => "dev", _ => "root" };
                var cpu = active ? 10 * Math.Pow(.78, i) * (.7 + random.NextDouble() * .6) : 0;
                var bytes = active ? (ulong)((1.9 + random.NextDouble()) * Math.Pow(.83, i) * Gb) : 5 * Mb;
                state = state.Record(new ProcessUsage(pid, DateTimeOffset.UnixEpoch,
                    active ? names[i] : $"kworker/{i % 12}:{i % 5}", owner, active ? 6 + (14 - i) * 2 : 2,
                    bytes, cpu, owner == "dev" ? 5 * Mb * Math.Pow(.72, i) : null, owner == "dev" ? 1 * Mb : null,
                    active ? commands[i] : null),
                    timestamp);
            }
        }
        var now = 60 * Stopwatch.Frequency;
        return state.Record(new CpuClockSample(4920), now)
            .Record(new LoadAverageSample(new(2.38, 1.92, 1.54)), now)
            .Record(new CpuTemperatureSample(new(
                Enumerable.Range(0, coreUse.Length).ToImmutableDictionary(i => i.ToString(), i => 42 + coreUse[i] * .32), 65)), now)
            .TakeFrame(now).Frame;
    }
}
