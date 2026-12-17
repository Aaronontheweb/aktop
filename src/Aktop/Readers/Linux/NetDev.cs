using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;

namespace Aktop.Readers.Linux;

internal sealed class LinuxNetworkReader : INetworkReader
{
    public NetworkCounters Read() =>
        Parse(LinuxFiles.ReadOptional("/proc/net/dev") ?? "", Stopwatch.GetElapsedTime(0));

    public static NetworkCounters Parse(string text, TimeSpan timestamp)
    {
        var interfaces = ImmutableArray.CreateBuilder<InterfaceCounters>();
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var separator = line.LastIndexOf(':');
            if (separator < 0)
                continue;

            var id = line[..separator].Trim().ToString();
            var fields = line[(separator + 1)..].ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            interfaces.Add(new InterfaceCounters(id, Counter(0), Counter(8),
                Counter(2) + Counter(10), Counter(3) + Counter(11), id == "lo"));

            ulong Counter(int index) => ulong.Parse(fields[index], CultureInfo.InvariantCulture);
        }
        return new NetworkCounters(timestamp, interfaces.ToImmutable());
    }
}
