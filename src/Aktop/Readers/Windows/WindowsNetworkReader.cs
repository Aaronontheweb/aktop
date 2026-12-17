using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsNetworkReader : INetworkReader
{
    private const int InterfaceStringLength = 256 + 1;
    private const int PhysicalAddressLength = 32;

    public unsafe NetworkCounters Read()
    {
        var error = GetIfTable2(out var table);
        using (table)
        {
            var timestamp = Stopwatch.GetElapsedTime(0);
            if (WindowsError.IsUnavailable(error))
                return new NetworkCounters(timestamp, []);
            if (error != 0)
                throw WindowsError.Failure(nameof(GetIfTable2), error);

            var native = (InterfaceTable*)table.DangerousGetHandle();
            var rows = new ReadOnlySpan<InterfaceRow>(&native->FirstRow, checked((int)native->Count));
            var interfaces = ImmutableArray.CreateBuilder<InterfaceCounters>();
            foreach (ref readonly var row in rows)
            {
                if (!WindowsInterface.ShouldInclude(row.OperStatus, row.Type, row.Flags, row.InOctets, row.OutOctets))
                    continue;

                fixed (ushort* alias = row.Alias)
                {
                    var name = new ReadOnlySpan<char>(alias, InterfaceStringLength);
                    var terminator = name.IndexOf('\0');
                    if (terminator >= 0)
                        name = name[..terminator];

                    if (!name.IsEmpty)
                        interfaces.Add(new InterfaceCounters(new string(name), row.InOctets, row.OutOctets,
                            row.InErrors + row.OutErrors, row.InDiscards + row.OutDiscards,
                            WindowsInterface.IsLoopback(row.Type)));
                }
            }

            return new NetworkCounters(timestamp, interfaces.ToImmutable());
        }
    }

    // MIB_IF_TABLE2 ends with a variable-length array. Declaring its first row preserves native padding.
    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceTable
    {
        public uint Count;
        public InterfaceRow FirstRow;
    }

    // MIB_IF_ROW2
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct InterfaceRow
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        public fixed ushort Alias[InterfaceStringLength];
        public fixed ushort Description[InterfaceStringLength];
        public uint AddressLength;
        public fixed byte PhysicalAddress[PhysicalAddressLength];
        public fixed byte PermanentPhysicalAddress[PhysicalAddressLength];
        public uint Mtu;
        public uint Type;
        public int TunnelType;
        public int MediaType;
        public int PhysicalMediumType;
        public int AccessType;
        public int DirectionType;
        public byte Flags;
        public int OperStatus;
        public int AdminStatus;
        public int MediaConnectState;
        public Guid NetworkGuid;
        public int ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPackets;
        public ulong InNUcastPackets;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtocols;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPackets;
        public ulong OutNUcastPackets;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQueueLength;
    }

    private sealed class SafeInterfaceTable() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle()
        {
            FreeMibTable(handle);
            return true;
        }
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial int GetIfTable2(out SafeInterfaceTable table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(nint table);
}

internal static class WindowsInterface
{
    private const int OperStatusUp = 1;
    private const uint SoftwareLoopback = 24;
    private const byte HardwareInterface = 1 << 0;

    public static bool IsLoopback(uint type) => type == SoftwareLoopback;

    public static bool ShouldInclude(int status, uint type, byte flags, ulong received, ulong sent) =>
        status == OperStatusUp &&
        (IsLoopback(type) || (flags & HardwareInterface) != 0 || received != 0 || sent != 0);
}
