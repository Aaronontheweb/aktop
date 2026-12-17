using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class Passwd
{
    public static Dictionary<uint, string> Parse(string text)
    {
        var users = new Dictionary<uint, string>();
        foreach (var line in text.Split('\n'))
        {
            var fields = line.Split(':');
            if (fields.Length >= 3 && uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var uid))
                users.TryAdd(uid, fields[0]);
        }
        return users;
    }
}
