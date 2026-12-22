// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The data type an option carries, decoded from its DeviceOption subtype in the <c>.com.vin</c>
/// option graph. Tells the read/write layer how to interpret the raw section bytes a
/// <see cref="DlsOptionMap"/> entry addresses.
/// </summary>
public enum DlsOptionDataType
{
    /// <summary>A boolean (enabled/disabled) option.</summary>
    Bool,
    /// <summary>An unsigned numeric option (value width/endianness given by its NumberType).</summary>
    UInt,
    /// <summary>An enumerated selection (value maps to a named choice).</summary>
    Selection,
    /// <summary>An ASCII/encoded string option (labels, phone numbers, …).</summary>
    Ascii,
    /// <summary>An opaque binary option (raw bytes).</summary>
    Raw,
    /// <summary>A date/time option.</summary>
    DateTime,
    /// <summary>A function option (a selection used to invoke a panel function).</summary>
    Function,
}

/// <summary>One option from the device option graph: its <see cref="OptionId"/> and decoded type.</summary>
public sealed record DlsOption
{
    public required OptionId Option { get; init; }
    public required DlsOptionDataType DataType { get; init; }

    /// <summary>
    /// For a numeric or selection option, the byte codec (width/endianness/encoding) for its value;
    /// null for other types, or for a selection option in an archive too old to carry one.
    /// </summary>
    public DlsNumberType? NumberType { get; init; }
}

/// <summary>
/// The typed option graph read from a DLS device archive (a <c>.com.vin</c>): every option the
/// device defines, with the data type decoded from its DeviceOption subtype. Each option's
/// <see cref="OptionId"/> is stored with the same layout as the section-number map
/// (<see cref="DlsOptionMap"/>), so the two join by <see cref="OptionId"/> to give each mapped
/// section both its on-wire placement and its data type.
/// </summary>
public sealed class DlsDeviceOptions
{
    public required IReadOnlyList<DlsOption> Options { get; init; }

    /// <summary>Parse the option graph from a DLS device archive (a <c>.com.vin</c>).</summary>
    public static DlsDeviceOptions Parse(byte[] data) => DlsDeviceOptionsReader.Parse(data);
}

// The DeviceOption subtype tag (Tyco.TSP.DeviceOptions.DeviceOptionType, a byte enum). The order
// is fixed by the wire format; it maps each record to its value-field layout and data type.
internal enum DeviceOptionType : byte
{
    ExtendedDeviceDateTimeOption = 0,
    ExtendedDeviceBoolOptionEnabled,
    ExtendedDeviceBoolOptionDisabled,
    DeviceBinaryFunctionOption,
    DeviceBinaryOption,
    DeviceBoolOptionEnabled,
    DeviceBoolOptionDisabled,
    DeviceDateTimeOption,
    DeviceFunctionOption,
    DeviceNumberOption,
    DeviceStringOption,
    DeviceSelectionOption,
    ZeroBasedDeviceNumberOption,
    FixedLengthDeviceStringOption,
    SimpleDeviceDateTimeOption,
}

/// <summary>
/// Re-expresses the tail of CommunicationDevice's deserialization that
/// <see cref="DlsDeviceReader"/> stops before: the template/index tables, then the DeviceOption
/// list. Only each option's <see cref="OptionId"/> and data type are kept; the value fields are
/// advanced past. Validated to parse every <c>.com.vin</c> in the DLS 1.71 catalog cleanly.
/// </summary>
internal static class DlsDeviceOptionsReader
{
    // Sentinel the writer uses for "no explicit value / default-filled" in NumberOption/BinaryOption.
    private const int DefaultValueSentinel = 0x0FFFFFFF;

    public static DlsDeviceOptions Parse(byte[] data)
    {
        var reader = new FastSerializationReader(data);
        DlsDeviceReader.ReadDevice(reader); // header + settings; leaves us at the template tables
        ushort version = reader.SerializationVersion;

        SkipTemplatesAndIndexTables(reader);

        var options = new List<DlsOption>();
        if (version >= 16)
        {
            // Grouped form: a total, then runs of (subtype, count, count × record).
            int total = reader.ReadOptimizedInt32();
            while (options.Count < total)
            {
                var subtype = (DeviceOptionType)reader.ReadByte();
                int count = reader.ReadOptimizedInt32();
                for (int i = 0; i < count; i++)
                    options.Add(ReadDeviceOption(reader, subtype, version));
            }
        }
        else
        {
            // Flat form: a total, then total × (subtype, record).
            int total = reader.ReadOptimizedInt32();
            for (int i = 0; i < total; i++)
            {
                var subtype = (DeviceOptionType)reader.ReadByte();
                options.Add(ReadDeviceOption(reader, subtype, version));
            }
        }

        return new DlsDeviceOptions { Options = options };
    }

    // 3 template counts, 13 index-table blocks (count + count×(index, int-list)), a pair table
    // (count + count×(int, int)), then two int-lists. Consumed only to reach the option list.
    private static void SkipTemplatesAndIndexTables(FastSerializationReader reader)
    {
        reader.ReadOptimizedInt32();
        reader.ReadOptimizedInt32();
        reader.ReadOptimizedInt32();

        for (int block = 0; block < 13; block++)
        {
            int count = reader.ReadOptimizedInt32();
            for (int i = 0; i < count; i++)
            {
                reader.ReadOptimizedInt32();
                reader.ReadList<int>();
            }
        }

        int pairCount = reader.ReadOptimizedInt32();
        for (int i = 0; i < pairCount; i++)
        {
            reader.ReadOptimizedInt32();
            reader.ReadOptimizedInt32();
        }

        reader.ReadList<int>();
        reader.ReadList<int>();
    }

    private static DlsOption ReadDeviceOption(FastSerializationReader reader, DeviceOptionType subtype, ushort version)
    {
        switch (subtype)
        {
            case DeviceOptionType.DeviceBoolOptionEnabled:
            case DeviceOptionType.DeviceBoolOptionDisabled:
                return Option(ReadOptionBase(reader), DlsOptionDataType.Bool);

            case DeviceOptionType.ExtendedDeviceBoolOptionEnabled:
            case DeviceOptionType.ExtendedDeviceBoolOptionDisabled:
            {
                var id = ReadOptionBase(reader);
                reader.ReadByteArray();                 // enable payload
                reader.ReadByteArray();                 // disable payload
                if (version >= 5) reader.ReadBoolean(); // default
                return Option(id, DlsOptionDataType.Bool);
            }

            case DeviceOptionType.DeviceNumberOption:
            case DeviceOptionType.ZeroBasedDeviceNumberOption:
            {
                var id = ReadNumberOption(reader);
                var numberType = (DlsNumberType)reader.ReadByte(); // value codec
                return Option(id, DlsOptionDataType.UInt, numberType);
            }

            case DeviceOptionType.DeviceSelectionOption:
            {
                var id = ReadSelectionOption(reader, version);
                DlsNumberType? numberType = version >= 8 ? (DlsNumberType)reader.ReadByte() : null;
                return Option(id, DlsOptionDataType.Selection, numberType);
            }

            case DeviceOptionType.DeviceFunctionOption:
            {
                var id = ReadSelectionOption(reader, version); // FunctionOption : SelectionOption
                DlsNumberType? numberType = version >= 9 ? (DlsNumberType)reader.ReadByte() : null;
                return Option(id, DlsOptionDataType.Function, numberType);
            }

            case DeviceOptionType.DeviceStringOption:
            case DeviceOptionType.FixedLengthDeviceStringOption:
            {
                var id = ReadOptionBase(reader);
                reader.ReadString();                    // current value
                reader.ReadOptimizedUInt16();           // byte-array size
                reader.ReadString();                    // pad character
                reader.ReadBoolean();                   // pad left
                SkipEncoding(reader);
                return Option(id, DlsOptionDataType.Ascii);
            }

            case DeviceOptionType.DeviceBinaryOption:
                return Option(ReadBinaryOption(reader, version), DlsOptionDataType.Raw);

            case DeviceOptionType.DeviceDateTimeOption:
            case DeviceOptionType.SimpleDeviceDateTimeOption:
            {
                var id = ReadOptionBase(reader);
                reader.SkipOptimizedDateTime();
                reader.ReadBoolean();                   // has date
                reader.ReadBoolean();                   // has time
                reader.ReadBoolean();                   // has seconds
                return Option(id, DlsOptionDataType.DateTime);
            }

            case DeviceOptionType.ExtendedDeviceDateTimeOption:
            {
                var id = ReadOptionBase(reader);
                reader.SkipOptimizedDateTime();         // DateTimeOption base
                reader.ReadBoolean();                   // enabled
                reader.ReadString();                    // error value
                reader.ReadInt32();                     // BitVector32
                reader.ReadInt32();                     // BitVector32
                reader.ReadByteArray();                 // disable date/time payload
                return Option(id, DlsOptionDataType.DateTime);
            }

            case DeviceOptionType.DeviceBinaryFunctionOption:
                throw new NotSupportedException(
                    "DeviceBinaryFunctionOption is not supported (not present in the catalog).");

            default:
                throw new NotSupportedException($"Unknown DeviceOptionType {subtype}.");
        }
    }

    // Option base = OptionID + BatchTags (one flags byte).
    private static OptionId ReadOptionBase(FastSerializationReader reader)
    {
        var id = DlsOptionMapReader.ReadOptionId(reader);
        reader.ReadByte(); // BatchTags
        return id;
    }

    private static OptionId ReadNumberOption(FastSerializationReader reader)
    {
        var id = ReadOptionBase(reader);
        int current = reader.ReadOptimizedInt32();
        if (current == DefaultValueSentinel) reader.ReadInt32();
        return id;
    }

    private static OptionId ReadSelectionOption(FastSerializationReader reader, ushort version)
    {
        var id = ReadOptionBase(reader);
        reader.ReadOptimizedInt32();                // current value
        if (version >= 2) reader.ReadOptimizedInt32(); // raw value
        return id;
    }

    private static OptionId ReadBinaryOption(FastSerializationReader reader, ushort version)
    {
        var id = ReadOptionBase(reader);
        if (version >= 16)
        {
            int length = reader.ReadOptimizedInt32();
            if (length == DefaultValueSentinel) reader.ReadByteArray(); // explicit bytes
            // else: default-filled, no bytes follow
        }
        else
        {
            reader.ReadByteArray();
        }
        return id;
    }

    // Encoding (DeviceStringOption): an optimized code then any encoding-specific payload. Only
    // advances — the option type is already known to be a string.
    private static void SkipEncoding(FastSerializationReader reader)
    {
        int code = reader.ReadOptimizedInt32();
        switch (code)
        {
            case 9000: // BCD
            case 9002: // IPv4
            case 9006: // DSC Unicode
            case 9007: // Hex firmware version
            case 9008: // BCD firmware version
            case 9009: // BCD hardware platform
                break;
            case 9004: // NumberEncoding
                SkipNumberEncoding(reader);
                break;
            case 9005: // LookupNumberEncoding : NumberEncoding + Dictionary<int,string>
                SkipNumberEncoding(reader);
                reader.SkipDictionaryIntString();
                break;
            case 9001: // DSCSpecialEncoding: ReadList<byte> + ReadList<char>
                reader.ReadList<byte>();
                reader.SkipCharArray();
                break;
            case 9003: // MixedEncoding: ReadList<MixedEncodingSetting>
                reader.SkipOwnedList(SkipMixedEncodingSetting);
                break;
            default:
                // Any other code is a plain code page (Encoding.GetEncoding): no extra payload.
                break;
        }
    }

    private static void SkipNumberEncoding(FastSerializationReader reader)
    {
        reader.ReadByte();            // number type
        reader.ReadOptimizedInt32();  // number style
        reader.ReadString();          // number format
    }

    private static void SkipMixedEncodingSetting(FastSerializationReader reader)
    {
        reader.ReadByte();            // byte count
        reader.ReadOptimizedInt32();  // char count
        SkipEncoding(reader);         // nested encoding
    }

    private static DlsOption Option(OptionId id, DlsOptionDataType type, DlsNumberType? numberType = null) =>
        new() { Option = id, DataType = type, NumberType = numberType };
}
