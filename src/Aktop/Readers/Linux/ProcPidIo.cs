using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class ProcPidIo
{
    public static (ulong? ReadBytes, ulong? WrittenBytes) Parse(string text)
    {
        ulong? read = null, written = null;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.StartsWith("read_bytes:", StringComparison.Ordinal))
                read = ulong.Parse(line[11..], CultureInfo.InvariantCulture);
            else if (line.StartsWith("write_bytes:", StringComparison.Ordinal))
                written = ulong.Parse(line[12..], CultureInfo.InvariantCulture);
        }
        return (read, written);
    }
}
