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

using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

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
/// Parsing a DLS install file, so it lives in the DLS reader assembly; it produces the
/// wire-vocabulary <see cref="DlsDeviceOptions"/> defined in DSC.TLink.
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
                var on = reader.ReadByteArray();
                var off = reader.ReadByteArray();
                bool otherwise = version >= 5 && reader.ReadBoolean(); // state for any other bytes
                return Option(id, DlsOptionDataType.Bool) with
                {
                    BoolStates = on is null || off is null ? null : new DlsBoolStates(on, off, otherwise),
                };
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
                var defaultText = reader.ReadString();
                reader.ReadOptimizedUInt16();           // byte-array size
                var pad = reader.ReadString();          // pad character; none = NUL
                bool padLeft = reader.ReadBoolean();
                var encoding = ReadEncoding(reader) with
                {
                    Pad = string.IsNullOrEmpty(pad) ? '\0' : pad[0],
                    PadLeft = padLeft,
                    FixedLength = subtype == DeviceOptionType.FixedLengthDeviceStringOption,
                    OddLength = (defaultText?.Length ?? 0) % 2 == 1,
                };
                return Option(id, DlsOptionDataType.Ascii, encoding: encoding);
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
                int dateLayout = reader.ReadInt32();    // BitVector32
                int timeLayout = reader.ReadInt32();    // BitVector32
                var notSet = reader.ReadByteArray();
                return Option(id, DlsOptionDataType.DateTime) with
                {
                    DateTimeFormat = new DlsDateTimeFormat(dateLayout, timeLayout, notSet),
                };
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

    // Encoding (DeviceStringOption): an optimized code then any encoding-specific payload. The code
    // (9000..9009, or any other value = a plain code page) selects the kind; the payload's values are
    // KEPT (a number codec, a lookup table, a byte→char table) so the UI can decode the string, instead
    // of being advanced past. Byte traversal is identical to the former skip, so the catalog-validated
    // read position does not move. The option type is already known to be a string.
    private static DlsStringEncoding ReadEncoding(FastSerializationReader reader)
    {
        int code = reader.ReadOptimizedInt32();
        switch (code)
        {
            case 9000: return new() { Kind = DlsEncodingKind.Bcd };
            case 9002: return new() { Kind = DlsEncodingKind.IPv4 };
            case 9006: return new() { Kind = DlsEncodingKind.DscUnicode };
            case 9007: return new() { Kind = DlsEncodingKind.FirmwareHex };
            case 9008: return new() { Kind = DlsEncodingKind.FirmwareBcd };
            case 9009: return new() { Kind = DlsEncodingKind.HardwareBcd };

            case 9004: // NumberEncoding
                return ReadNumberEncoding(reader, DlsEncodingKind.Number);

            case 9005: // LookupNumberEncoding : NumberEncoding + Dictionary<int,string>
            {
                var number = ReadNumberEncoding(reader, DlsEncodingKind.LookupNumber);
                var lookup = reader.ReadDictionaryIntString();
                return number with { Lookup = lookup };
            }

            case 9001: // DSCSpecialEncoding: ReadList<byte> + ReadList<char>
            {
                var specialBytes = reader.ReadList<byte>() ?? new List<byte>();
                var specialChars = reader.ReadCharArray();
                return new()
                {
                    Kind = DlsEncodingKind.DscSpecial,
                    SpecialBytes = specialBytes,
                    SpecialChars = specialChars,
                };
            }

            case 9003: // MixedEncoding: ReadList<MixedEncodingSetting>. The list is written in the
                       // serializer's ObjectArray / BinaryFormatter form, which the reader only advances
                       // past (no NRBF parse), so the segments are not materialized here — the kind is
                       // captured and the value falls back to raw hex (materializing is a follow-up).
                reader.SkipOwnedList(AdvanceMixedEncodingSetting);
                return new() { Kind = DlsEncodingKind.Mixed };

            default:
                // Any other code is a plain code page (Encoding.GetEncoding): no extra payload.
                return DlsStringEncoding.ForCodePage(code);
        }
    }

    private static DlsStringEncoding ReadNumberEncoding(FastSerializationReader reader, DlsEncodingKind kind)
    {
        var numberType = (DlsNumberType)reader.ReadByte(); // number type
        int numberStyle = reader.ReadOptimizedInt32();     // number style
        string? numberFormat = reader.ReadString();        // number format
        return new()
        {
            Kind = kind,
            NumberType = numberType,
            NumberStyle = numberStyle,
            NumberFormat = numberFormat,
        };
    }

    // One MixedEncoding segment: a byte count, a char count, then a nested encoding. We materialize the
    // nested encoding via ReadEncoding and discard it (the segment list itself is not kept — see 9003),
    // which consumes exactly the bytes the former SkipMixedEncodingSetting did.
    private static void AdvanceMixedEncodingSetting(FastSerializationReader reader)
    {
        reader.ReadByte();            // byte count
        reader.ReadOptimizedInt32();  // char count
        ReadEncoding(reader);         // nested encoding (read then discarded; same byte traversal)
    }

    private static DlsOption Option(
        OptionId id, DlsOptionDataType type, DlsNumberType? numberType = null, DlsStringEncoding? encoding = null) =>
        new() { Option = id, DataType = type, NumberType = numberType, Encoding = encoding };
}
