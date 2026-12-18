using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop.Tests.Window;

internal static class ExampleFrame
{
    private const ulong Gb = 1_000_000_000;
    private const ulong Mb = 1_000_000;

    public static DashboardFrame CreateWithBattery() => Create() with
    {
        Battery = new BatteryReading(82, BatteryState.Discharging, false, TimeSpan.FromMinutes(134))
    };

    public static DashboardFrame Create(int coreCount = 12)
    {
        var random = new Random(11);
        var state = DashboardState.Empty;
        var coreUse = new double[coreCount];
        (string Name, string Owner, string Command, int Parent)[] programs =
        [
            ("systemd", "root", "/usr/lib/systemd/systemd", -1),
            ("systemd", "dev", "/usr/lib/systemd/systemd --user", 0),
            ("firefox", "dev", "/usr/bin/firefox --new-window", 1),
            ("Web Content", "dev", "/usr/lib/firefox/firefox -contentproc -childID 1", 2),
            ("Web Content", "dev", "/usr/lib/firefox/firefox -contentproc -childID 2", 2),
            ("rider", "dev", "/opt/rider/bin/rider /work/aktop", 1),
            ("dotnet", "dev", "dotnet run --project src/Aktop", 5),
            ("gnome-shell", "dev", "gnome-shell --wayland", 1),
            ("Xwayland", "dev", "/usr/bin/Xwayland :0 -rootless", 7),
            ("pipewire", "dev", "/usr/bin/pipewire", 1),
            ("postgres", "postgres", "/usr/bin/postgres -D /var/lib/postgresql/data", 0),
            ("dockerd", "root", "/usr/bin/dockerd -H fd://", 0),
            ("containerd", "root", "/usr/bin/containerd", 0),
            ("redis-server", "redis", "/usr/bin/redis-server 127.0.0.1:6379", 0)
        ];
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
                if (i < programs.Length)
                {
                    var (name, owner, command, parent) = programs[i];
                    var cpu = 10 * Math.Pow(.78, i) * (.7 + random.NextDouble() * .6);
                    var bytes = (ulong)((1.9 + random.NextDouble()) * Math.Pow(.83, i) * Gb);
                    state = state.Record(new ProcessUsage(Pid(i), DateTimeOffset.UnixEpoch.AddSeconds(i),
                        name, owner, 6 + (14 - i) * 2, i < 2 ? 12 * Mb : bytes, i == 0 ? .2 : cpu,
                        owner == "dev" ? 5 * Mb * Math.Pow(.72, i) : null, owner == "dev" ? 1 * Mb : null,
                        command, parent < 0 ? 0 : Pid(parent)), timestamp);
                }
                else
                {
                    state = state.Record(new ProcessUsage(Pid(i), DateTimeOffset.UnixEpoch, $"kworker/{i % 12}:{i % 5}",
                        "root", 2, 5 * Mb, 0, null, null), timestamp);
                }
            }
        }
        var now = 60 * Stopwatch.Frequency;
        return state.Record(new CpuClockSample(4920), now)
            .Record(new LoadAverageSample(new(2.38, 1.92, 1.54)), now)
            .Record(new CpuTemperatureSample(new(
                Enumerable.Range(0, coreUse.Length).ToImmutableDictionary(i => i.ToString(), i => 42 + coreUse[i] * .32), 65)), now)
            .TakeFrame(now).Frame;
    }

    private static int Pid(int index) => index == 0 ? 1 : 800 + index * 83;
}
