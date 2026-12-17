namespace Aktop.Readers.Linux;

internal static class CpuInfo
{
    public static string? Parse(string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var separator = line.IndexOf(':');
            if (separator >= 0 && line[..separator].Trim().SequenceEqual("model name"))
            {
                var model = line[(separator + 1)..].Trim();
                if (!model.IsEmpty)
                    return model.ToString();
            }
        }
        return null;
    }
}
