using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal static partial class MacOSDiskIo
{
    private const string IoKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string BlockStorageDriver = "IOBlockStorageDriver";
    private const uint Utf8 = 0x08000100; // kCFStringEncodingUTF8
    private const nint Signed64 = 4; // kCFNumberSInt64Type

    public static (ulong? Read, ulong? Written) Read(string wholeDisk)
    {
        var name = CfStringCreate(0, wholeDisk, Utf8);
        if (name == 0)
            return default;
        try
        {
            var key = CfStringCreate(0, "BSD Name", Utf8);
            if (key == 0)
                return default;

            try
            {
                var match = IoServiceMatching("IOMedia");
                if (match == 0)
                    return default;

                CfDictionarySetValue(match, key, name);
                // This call consumes the matching dictionary even on failure.
                if (IoServiceGetMatchingServices(0, match, out var iterator) != 0 || iterator == 0)
                    return default;

                try
                {
                    var media = IoIteratorNext(iterator);
                    return media == 0 ? default : ReadBackingDriver(media);
                }
                finally
                {
                    IoObjectRelease(iterator);
                }
            }
            finally
            {
                CfRelease(key);
            }
        }
        finally
        {
            CfRelease(name);
        }
    }

    // APFS whole disks can be synthesized. Their IOService parents lead from the
    // container through its physical store to the block storage driver.
    // https://github.com/apple-opensource/bless/blob/master/libbless/APFS/BLAPFSUtilities.c
    private static (ulong? Read, ulong? Written) ReadBackingDriver(uint media)
    {
        var entry = media;
        try
        {
            while (IoObjectConformsTo(entry, BlockStorageDriver) == 0)
            {
                if (IoRegistryEntryGetParentEntry(entry, "IOService", out var parent) != 0 || parent == 0)
                    return default;

                IoObjectRelease(entry);
                entry = parent;
            }

            if (IoRegistryEntryCreateCfProperties(entry, out var properties, 0, 0) != 0 || properties == 0)
                return default;

            try
            {
                var statistics = Lookup(properties, "Statistics");
                if (statistics == 0 || CfGetTypeId(statistics) != CfDictionaryGetTypeId())
                    return default;

                return (ReadBytes(statistics, "Bytes (Read)"), ReadBytes(statistics, "Bytes (Write)"));
            }
            finally
            {
                CfRelease(properties);
            }
        }
        finally
        {
            IoObjectRelease(entry);
        }
    }

    private static ulong? ReadBytes(nint statistics, string key)
    {
        var number = Lookup(statistics, key);
        return number != 0 && CfGetTypeId(number) == CfNumberGetTypeId() &&
            CfNumberGetValue(number, Signed64, out var value) != 0 ? unchecked((ulong)value) : null;
    }

    private static nint Lookup(nint dictionary, string key)
    {
        var cfKey = CfStringCreate(0, key, Utf8);
        if (cfKey == 0)
            return 0;
        try
        {
            return CfDictionaryGetValue(dictionary, cfKey);
        }
        finally
        {
            CfRelease(cfKey);
        }
    }

    [LibraryImport(IoKit, EntryPoint = "IOServiceMatching", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint IoServiceMatching(string name);

    [LibraryImport(IoKit, EntryPoint = "IOServiceGetMatchingServices")]
    private static partial int IoServiceGetMatchingServices(uint mainPort, nint matching, out uint iterator);

    [LibraryImport(IoKit, EntryPoint = "IOIteratorNext")]
    private static partial uint IoIteratorNext(uint iterator);

    [LibraryImport(IoKit, EntryPoint = "IOObjectConformsTo", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int IoObjectConformsTo(uint entry, string name);

    [LibraryImport(IoKit, EntryPoint = "IORegistryEntryGetParentEntry", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int IoRegistryEntryGetParentEntry(uint entry, string plane, out uint parent);

    [LibraryImport(IoKit, EntryPoint = "IORegistryEntryCreateCFProperties")]
    private static partial int IoRegistryEntryCreateCfProperties(uint entry, out nint properties, nint allocator, uint options);

    [LibraryImport(IoKit, EntryPoint = "IOObjectRelease")]
    private static partial int IoObjectRelease(uint entry);

    [LibraryImport(CoreFoundation, EntryPoint = "CFStringCreateWithCString", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CfStringCreate(nint allocator, string value, uint encoding);

    [LibraryImport(CoreFoundation, EntryPoint = "CFDictionarySetValue")]
    private static partial void CfDictionarySetValue(nint dictionary, nint key, nint value);

    [LibraryImport(CoreFoundation, EntryPoint = "CFDictionaryGetValue")]
    private static partial nint CfDictionaryGetValue(nint dictionary, nint key);

    [LibraryImport(CoreFoundation, EntryPoint = "CFNumberGetValue")]
    private static partial byte CfNumberGetValue(nint number, nint type, out long value);

    [LibraryImport(CoreFoundation, EntryPoint = "CFGetTypeID")]
    private static partial nuint CfGetTypeId(nint value);

    [LibraryImport(CoreFoundation, EntryPoint = "CFDictionaryGetTypeID")]
    private static partial nuint CfDictionaryGetTypeId();

    [LibraryImport(CoreFoundation, EntryPoint = "CFNumberGetTypeID")]
    private static partial nuint CfNumberGetTypeId();

    [LibraryImport(CoreFoundation, EntryPoint = "CFRelease")]
    private static partial void CfRelease(nint value);
}
