using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class BlockStat
{
    public static (ulong? ReadBytes, ulong? WrittenBytes, TimeSpan? BusyTime) Parse(string? text)
    {
        if (text is null)
            return (null, null, null);

        var fields = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return (Counter(2) * 512, Counter(6) * 512, TimeSpan.FromMilliseconds(Counter(9)));

        ulong Counter(int index) => ulong.Parse(fields[index], CultureInfo.InvariantCulture);
    }
}
