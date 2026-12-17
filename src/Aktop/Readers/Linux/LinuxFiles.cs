namespace Aktop.Readers.Linux;

internal static class LinuxFiles
{
    public static string? ReadOptional(string path)
    {
        try
        {
            return ReadUnlessDenied(path);
        }
        catch (IOException error) when (IsMissing(error))
        {
            return null;
        }
    }

    public static string? ReadUnlessDenied(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A procfs file can open successfully and then report ESRCH when read.
    public static bool IsMissing(IOException error) =>
        error is FileNotFoundException or DirectoryNotFoundException || error.HResult == 3; // ESRCH
}
