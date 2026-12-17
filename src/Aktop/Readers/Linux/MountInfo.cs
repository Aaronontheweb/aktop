namespace Aktop.Readers.Linux;

internal static class MountInfo
{
    internal sealed record Mount(string Point, string Device, bool IsFileSystemRoot);

    public static IEnumerable<Mount> Parse(string text)
    {
        var mounts = new Dictionary<string, Mount>(StringComparer.Ordinal);
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.IsEmpty)
                continue;

            var fields = line.ToString().Split(' ');
            var device = fields[2];
            var type = fields[Array.IndexOf(fields, "-", 6) + 1];
            // Major zero is anonymous (e.g. proc, tmpfs and network mounts). Major seven is loop.
            if (device.StartsWith("0:", StringComparison.Ordinal) ||
                device.StartsWith("7:", StringComparison.Ordinal) || type == "squashfs")
                continue;

            var mount = new Mount(Unescape(fields[4]), device, fields[3] == "/");
            // If a subtree bind mount appeared first, prefer the whole filesystem's mount.
            if (!mounts.TryGetValue(device, out var previous) || (!previous.IsFileSystemRoot && mount.IsFileSystemRoot))
                mounts[device] = mount;
        }

        return mounts.Values;
    }

    private static string Unescape(string path) => path
        .Replace(@"\040", " ", StringComparison.Ordinal)
        .Replace(@"\011", "\t", StringComparison.Ordinal)
        .Replace(@"\012", "\n", StringComparison.Ordinal)
        .Replace(@"\134", "\\", StringComparison.Ordinal);
}
