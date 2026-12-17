using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacOSNetworkReader : INetworkReader
{
    private const int NoBufferSpace = 55; // ENOBUFS
    private const int InterfaceNameSize = 16; // IF_NAMESIZE

    public NetworkCounters Read()
    {
        int* mib = stackalloc int[] { 4, 17, 0, 0, 6, 0 }; // CTL_NET, PF_ROUTE, 0, 0, NET_RT_IFLIST2, 0
        while (true)
        {
            nuint size = 0;
            if (MacOSNative.Sysctl(mib, 6, null, ref size, null, 0) != 0)
                return UnavailableOrThrow(Marshal.GetLastPInvokeError());

            if (size == 0)
                return new NetworkCounters(Stopwatch.GetElapsedTime(0), []);

            // Interfaces and their addresses can change between the size query and the read.
            var bytes = new byte[checked((int)size + 4096)];
            size = (nuint)bytes.Length;
            fixed (byte* buffer = bytes)
            {
                if (MacOSNative.Sysctl(mib, 6, buffer, ref size, null, 0) == 0)
                    return MacOSInterfaceList.Parse(bytes.AsSpan(0, checked((int)size)), Stopwatch.GetElapsedTime(0), ReadName);

                var error = Marshal.GetLastPInvokeError();
                if (error is not (MacOSNative.NoMemory or NoBufferSpace))
                    return UnavailableOrThrow(error);
            }
        }
    }

    private static NetworkCounters UnavailableOrThrow(int error) =>
        MacOSNative.IsDenied(error) || MacOSNative.IsMissing(error)
            ? new NetworkCounters(Stopwatch.GetElapsedTime(0), [])
            : throw MacOSNative.Failure("sysctl NET_RT_IFLIST2", error);

    private static string? ReadName(uint index)
    {
        var name = stackalloc byte[InterfaceNameSize];
        if (IfIndexToName(index, name) != 0)
            return MacOSUtf8.ReadString(new ReadOnlySpan<byte>(name, InterfaceNameSize));

        var error = Marshal.GetLastPInvokeError();
        // ENXIO means the interface went away after the snapshot.
        return error == 6 || MacOSNative.IsMissing(error) || MacOSNative.IsDenied(error)
            ? null
            : throw MacOSNative.Failure(nameof(IfIndexToName), error);
    }

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "if_indextoname", SetLastError = true)]
    private static partial nint IfIndexToName(uint index, byte* name);
}

internal static class MacOSInterfaceList
{
    private const int RouteHeaderSize = 4;
    private const byte RouteVersion = 5; // RTM_VERSION
    private const byte InterfaceInfo2 = 0x12; // RTM_IFINFO2
    private const int InterfaceUp = 0x1;
    private const int InterfaceLoopback = 0x8;

    // net/if.h and net/if_var.h, shared by arm64 and x64.
    internal const int InterfaceHeaderSize = 160;
    internal const int DataOffset = 32;

    public static NetworkCounters Parse(ReadOnlySpan<byte> bytes, TimeSpan timestamp, Func<uint, string?> readName)
    {
        var interfaces = ImmutableArray.CreateBuilder<InterfaceCounters>();
        while (!bytes.IsEmpty)
        {
            if (bytes.Length < RouteHeaderSize)
                throw new FormatException("Truncated NET_RT_IFLIST2 message header.");

            var length = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
            if (length < RouteHeaderSize || length > bytes.Length)
                throw new FormatException("Invalid NET_RT_IFLIST2 message length.");

            var message = bytes[..length];
            bytes = bytes[length..];
            if (message[2] != RouteVersion || message[3] != InterfaceInfo2)
                continue;

            if (message.Length < InterfaceHeaderSize)
                throw new FormatException("Truncated RTM_IFINFO2 message.");

            var flags = BinaryPrimitives.ReadInt32LittleEndian(message[8..]);
            if ((flags & InterfaceUp) == 0)
                continue;

            var index = BinaryPrimitives.ReadUInt16LittleEndian(message[12..]);
            var name = readName(index);
            if (string.IsNullOrEmpty(name))
                continue;

            var data = message[DataOffset..];
            interfaces.Add(new InterfaceCounters(name, Counter(data, 64), Counter(data, 72),
                Counter(data, 32) + Counter(data, 48), Counter(data, 96), (flags & InterfaceLoopback) != 0));
        }
        return new NetworkCounters(timestamp, interfaces.ToImmutable());

        static ulong Counter(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
    }
}
