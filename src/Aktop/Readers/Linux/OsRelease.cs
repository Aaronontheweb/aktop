using System.Text;

namespace Aktop.Readers.Linux;

internal static class OsRelease
{
    public static string? Parse(string text)
    {
        const string key = "PRETTY_NAME=";
        string? name = null;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.StartsWith(key, StringComparison.Ordinal))
                name = Unquote(line[key.Length..].Trim());
        }
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private static string Unquote(ReadOnlySpan<char> value)
    {
        if (value is ['\'', .. var literal, '\''])
            return literal.ToString();

        if (value is ['"', .. var quoted, '"'])
            value = quoted;

        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length && value[i + 1] is '\\' or '"' or '\'' or '$' or '`')
                i++;
            result.Append(value[i]);
        }
        return result.ToString();
    }
}
