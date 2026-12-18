using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Aktop.Readers.Linux;

internal static partial class LinuxFiles
{
    private const int CloseOnExec = 0x80000; // O_CLOEXEC on Linux
    private const int Interrupted = 4; // EINTR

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

    // The per-process files are read-only procfs snapshots. Read them directly to avoid
    // a FileStream's file metadata, advisory lock and buffers for each short read.
    public static (string? Text, bool Missing) ReadProcessFile(string path)
    {
        int fd;
        int error;
        do
        {
            fd = Open(path, CloseOnExec);
            error = Marshal.GetLastPInvokeError();
        } while (fd < 0 && error == Interrupted);

        if (fd < 0)
            return ReadError(path, error);

        try
        {
            return ReadProcessFile(fd, path);
        }
        finally
        {
            Close(fd);
        }
    }

    private static unsafe (string? Text, bool Missing) ReadProcessFile(int fd, string path)
    {
        Span<byte> buffer = stackalloc byte[4096];
        ArrayBufferWriter<byte>? overflow = null;
        var used = 0;
        while (true)
        {
            nint count;
            fixed (byte* destination = buffer[used..])
                count = Read(fd, destination, (nuint)(buffer.Length - used));

            if (count < 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == Interrupted)
                    continue;
                return ReadError(path, error);
            }

            if (count == 0)
            {
                if (overflow is null)
                    return (Encoding.UTF8.GetString(buffer[..used]), false);

                overflow.Write(buffer[..used]);
                return (Encoding.UTF8.GetString(overflow.WrittenSpan), false);
            }

            used += (int)count;
            if (used == buffer.Length)
            {
                overflow ??= new ArrayBufferWriter<byte>(buffer.Length * 2);
                overflow.Write(buffer);
                used = 0;
            }
        }
    }

    private static (string? Text, bool Missing) ReadError(string path, int error) => error switch
    {
        1 or 13 => (null, false), // EPERM or EACCES
        2 or 3 or 20 => (null, true), // ENOENT, ESRCH or ENOTDIR
        _ => throw new IOException($"Could not read {path} (errno {error}).", new Win32Exception(error))
    };

    // O_RDONLY is zero. The variadic mode argument is only used when creating a file.
    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static unsafe partial nint Read(int fd, byte* buffer, nuint count);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fd);
}
