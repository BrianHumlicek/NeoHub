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

using System.Collections;
using System.Text;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The one-byte type tags used by <see cref="FastSerializationReader"/>. Values are fixed by
/// the wire format (NullType is 128 and the rest follow in order); only the tags this reader
/// actually dispatches on are consumed here, but the full set is kept so the numbering stays
/// correct.
/// </summary>
internal enum SerializedType : byte
{
    NullType = 128,
    NullSequenceType,
    DBNullType,
    DBNullSequenceType,
    OtherType,
    BooleanTrueType,
    BooleanFalseType,
    ByteType,
    SByteType,
    CharType,
    DecimalType,
    DoubleType,
    SingleType,
    Int16Type,
    Int32Type,
    Int64Type,
    UInt16Type,
    UInt32Type,
    UInt64Type,
    ZeroByteType,
    ZeroSByteType,
    ZeroCharType,
    ZeroDecimalType,
    ZeroDoubleType,
    ZeroSingleType,
    ZeroInt16Type,
    ZeroInt32Type,
    ZeroInt64Type,
    ZeroUInt16Type,
    ZeroUInt32Type,
    ZeroUInt64Type,
    OneByteType,
    OneSByteType,
    OneCharType,
    OneDecimalType,
    OneDoubleType,
    OneSingleType,
    OneInt16Type,
    OneInt32Type,
    OneInt64Type,
    OneUInt16Type,
    OneUInt32Type,
    OneUInt64Type,
    MinusOneInt16Type,
    MinusOneInt32Type,
    MinusOneInt64Type,
    OptimizedInt16Type,
    OptimizedInt16NegativeType,
    OptimizedUInt16Type,
    OptimizedInt32Type,
    OptimizedInt32NegativeType,
    OptimizedUInt32Type,
    OptimizedInt64Type,
    OptimizedInt64NegativeType,
    OptimizedUInt64Type,
    OptimizedDateTimeType,
    OptimizedTimeSpanType,
    EmptyStringType,
    SingleSpaceType,
    SingleCharStringType,
    YStringType,
    NStringType,
    DateTimeType,
    MinDateTimeType,
    MaxDateTimeType,
    TimeSpanType,
    ZeroTimeSpanType,
    GuidType,
    EmptyGuidType,
    BitVector32Type,
    DuplicateValueType,
    DuplicateValueSequenceType,
    BitArrayType,
    TypeType,
    SingleInstanceType,
    ArrayListType,
    ObjectArrayType,
    EmptyTypedArrayType,
    EmptyObjectArrayType,
    NonOptimizedTypedArrayType,
    FullyOptimizedTypedArrayType,
    PartiallyOptimizedTypedArrayType,
    OtherTypedArrayType,
    BooleanArrayType,
    ByteArrayType,
    CharArrayType,
    DateTimeArrayType,
    DecimalArrayType,
    DoubleArrayType,
    SingleArrayType,
    GuidArrayType,
    Int16ArrayType,
    Int32ArrayType,
    Int64ArrayType,
    SByteArrayType,
    TimeSpanArrayType,
    UInt16ArrayType,
    UInt32ArrayType,
    UInt64ArrayType,
    StringArrayType,
}

/// <summary>
/// Read-only port of the "optimized" binary serializer the DLS client uses for its device
/// option-map archives (Simon Hewitt's <i>SerializationReader</i> / <i>SerializationWriter</i>,
/// from "Optimizing Serialization in .NET"). Only the read path, and only the subset of tags
/// the option-ID/section-number maps actually use, is implemented; anything else throws
/// <see cref="NotSupportedException"/> rather than silently misreading.
/// </summary>
/// <remarks>
/// Stream layout: a 4-byte little-endian offset to the token tables, then the main data at
/// offset 4, then at that offset the string-token table (an optimized count followed by raw
/// length-prefixed strings) and the object-token table (an optimized count; this port requires
/// it to be empty, which holds for the option maps since they serialize no boxed objects).
/// Integers are LEB128 varints; typed arrays carry an element-type tag, an optimize-flags tag,
/// an optimized length, then each element either as a varint (optimized) or fixed-width.
/// </remarks>
internal sealed class FastSerializationReader : BinaryReader
{
    private static readonly BitArray FullyOptimizableTypedArray = new BitArray(0);

    private readonly string[] _stringTokens;

    public ushort SerializationVersion { get; set; }
    public string SerializationFileVersion { get; set; } = "";

    public FastSerializationReader(byte[] data)
        : base(new MemoryStream(data, writable: false), Encoding.UTF8)
    {
        int endPosition = ReadInt32();
        BaseStream.Position = endPosition;

        _stringTokens = new string[ReadOptimizedInt32()];
        for (int i = 0; i < _stringTokens.Length; i++)
            _stringTokens[i] = base.ReadString();

        int objectTokenCount = ReadOptimizedInt32();
        if (objectTokenCount != 0)
            throw new NotSupportedException(
                $"Object token table is not supported (found {objectTokenCount} entries).");

        BaseStream.Position = 4;
    }

    // ---- varints -------------------------------------------------------------------------

    public int ReadOptimizedInt32()
    {
        int value = 0;
        int shift = 0;
        byte b;
        do
        {
            b = ReadByte();
            value |= (b & 0x7F) << shift;
            shift += 7;
        }
        while ((b & 0x80) != 0);
        return value;
    }

    public short ReadOptimizedInt16() => (short)ReadOptimizedInt32();

    public uint ReadOptimizedUInt32()
    {
        uint value = 0;
        int shift = 0;
        byte b;
        do
        {
            b = ReadByte();
            value |= (uint)((b & 0x7F) << shift);
            shift += 7;
        }
        while ((b & 0x80) != 0);
        return value;
    }

    public ushort ReadOptimizedUInt16() => (ushort)ReadOptimizedUInt32();

    // ---- strings -------------------------------------------------------------------------

    /// <summary>Optimized (token-table) string read; the base class' raw string read is kept
    /// for the token table itself (<see cref="BinaryReader.ReadString"/>).</summary>
    public override string? ReadString() => ReadOptimizedString();

    public string? ReadOptimizedString()
    {
        var code = ReadTypeCode();
        if ((int)code < 128)
            return _stringTokens[(ReadOptimizedInt32() << 7) + (int)code];

        return code switch
        {
            SerializedType.NullType => null,
            SerializedType.YStringType => "Y",
            SerializedType.NStringType => "N",
            SerializedType.SingleCharStringType => char.ToString(ReadChar()),
            SerializedType.SingleSpaceType => " ",
            SerializedType.EmptyStringType => string.Empty,
            _ => throw new NotSupportedException($"Unsupported string type tag {code}."),
        };
    }

    // ---- byte array ----------------------------------------------------------------------

    public byte[]? ReadByteArray()
    {
        return ReadTypeCode() switch
        {
            SerializedType.NullType => null,
            SerializedType.EmptyTypedArrayType => Array.Empty<byte>(),
            _ => ReadRawByteArray(),
        };
    }

    private byte[] ReadRawByteArray() => ReadBytes(ReadOptimizedInt32());

    // ---- typed numeric arrays ------------------------------------------------------------

    public int[]? ReadInt32Array()
    {
        var code = ReadTypeCode();
        return code switch
        {
            SerializedType.NullType => null,
            SerializedType.EmptyTypedArrayType => Array.Empty<int>(),
            _ => ReadInt32ArrayBody(code),
        };
    }

    private int[] ReadInt32ArrayBody(SerializedType code)
    {
        BitArray? flags = ReadTypedArrayOptimizeFlags(code);
        var array = new int[ReadOptimizedInt32()];
        for (int i = 0; i < array.Length; i++)
            array[i] = IsOptimized(flags, i) ? ReadOptimizedInt32() : ReadInt32();
        return array;
    }

    public ushort[]? ReadUInt16Array()
    {
        var code = ReadTypeCode();
        return code switch
        {
            SerializedType.NullType => null,
            SerializedType.EmptyTypedArrayType => Array.Empty<ushort>(),
            _ => ReadUInt16ArrayBody(code),
        };
    }

    private ushort[] ReadUInt16ArrayBody(SerializedType code)
    {
        BitArray? flags = ReadTypedArrayOptimizeFlags(code);
        var array = new ushort[ReadOptimizedUInt32()];
        for (int i = 0; i < array.Length; i++)
            array[i] = IsOptimized(flags, i) ? ReadOptimizedUInt16() : ReadUInt16();
        return array;
    }

    public short[]? ReadInt16Array()
    {
        var code = ReadTypeCode();
        return code switch
        {
            SerializedType.NullType => null,
            SerializedType.EmptyTypedArrayType => Array.Empty<short>(),
            _ => ReadInt16ArrayBody(code),
        };
    }

    private short[] ReadInt16ArrayBody(SerializedType code)
    {
        BitArray? flags = ReadTypedArrayOptimizeFlags(code);
        var array = new short[ReadOptimizedInt32()];
        for (int i = 0; i < array.Length; i++)
            array[i] = IsOptimized(flags, i) ? ReadOptimizedInt16() : ReadInt16();
        return array;
    }

    // ---- generic list (element-type tag then the matching typed array) -------------------

    public List<T>? ReadList<T>()
    {
        var code = ReadTypeCode();
        if (code == SerializedType.NullType)
            return null;
        if (code == SerializedType.EmptyTypedArrayType)
            return new List<T>();

        object array = code switch
        {
            SerializedType.Int32ArrayType => ReadInt32Array()!,
            SerializedType.UInt16ArrayType => ReadUInt16Array()!,
            SerializedType.Int16ArrayType => ReadInt16Array()!,
            SerializedType.ByteArrayType => ReadRawByteArray(),
            _ => throw new NotSupportedException($"Unsupported list element tag {code}."),
        };

        return new List<T>((T[])array);
    }

    // ---- string dictionary (settings) ---------------------------------------------------

    /// <summary>
    /// Read a string-keyed, string-valued dictionary (the device settings). Mirrors
    /// ReadDictionary&lt;string,string&gt;: a tagged key string-array then a tagged value
    /// string-array, paired by position.
    /// </summary>
    public Dictionary<string, string?> ReadStringDictionary()
    {
        var keys = ReadTaggedStringArray();
        var values = ReadTaggedStringArray();

        var dict = new Dictionary<string, string?>(keys.Length);
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i] ?? throw new NotSupportedException("Dictionary key was null.");
            dict[key] = i < values.Length ? values[i] : null;
        }
        return dict;
    }

    private string?[] ReadTaggedStringArray()
    {
        var code = ReadTypeCode();
        return code switch
        {
            SerializedType.NullType => Array.Empty<string?>(),
            SerializedType.EmptyTypedArrayType => Array.Empty<string?>(),
            SerializedType.EmptyObjectArrayType => Array.Empty<string?>(),
            SerializedType.StringArrayType => ReadOptimizedStringArray(),
            _ => throw new NotSupportedException($"Unsupported string-array tag {code}."),
        };
    }

    /// <summary>
    /// Read an optimized string array: an optimized count then each element, with the
    /// null-run and duplicate-run optimizations the writer emits. Port of
    /// ReadOptimizedObjectArray typed to string.
    /// </summary>
    public string?[] ReadOptimizedStringArray()
    {
        int count = ReadOptimizedInt32();
        var array = new string?[count];
        for (int i = 0; i < count; i++)
        {
            var code = ReadTypeCode();
            switch (code)
            {
                case SerializedType.NullSequenceType:
                    i += ReadOptimizedInt32();
                    break;
                case SerializedType.DuplicateValueSequenceType:
                {
                    var value = ProcessObjectString(ReadTypeCode());
                    array[i] = value;
                    int run = ReadOptimizedInt32();
                    while (run-- > 0)
                        array[++i] = value;
                    break;
                }
                case SerializedType.NullType:
                    break;
                default:
                    array[i] = ProcessObjectString(code);
                    break;
            }
        }
        return array;
    }

    private string? ProcessObjectString(SerializedType code)
    {
        if ((int)code < 128)
            return _stringTokens[(ReadOptimizedInt32() << 7) + (int)code];

        return code switch
        {
            SerializedType.NullType => null,
            SerializedType.EmptyStringType => string.Empty,
            SerializedType.YStringType => "Y",
            SerializedType.NStringType => "N",
            SerializedType.SingleSpaceType => " ",
            SerializedType.SingleCharStringType => char.ToString(ReadChar()),
            _ => throw new NotSupportedException($"Unsupported string-array element tag {code}."),
        };
    }

    // ---- helpers -------------------------------------------------------------------------

    private SerializedType ReadTypeCode() => (SerializedType)ReadByte();

    private BitArray? ReadTypedArrayOptimizeFlags(SerializedType code) => code switch
    {
        SerializedType.FullyOptimizedTypedArrayType => FullyOptimizableTypedArray,
        SerializedType.PartiallyOptimizedTypedArrayType => ReadOptimizedBitArray(),
        SerializedType.NonOptimizedTypedArrayType => null,
        _ => throw new NotSupportedException($"Unsupported typed-array optimize tag {code}."),
    };

    private static bool IsOptimized(BitArray? flags, int index) =>
        flags != null && (ReferenceEquals(flags, FullyOptimizableTypedArray) || flags[index]);

    private BitArray ReadOptimizedBitArray()
    {
        int length = ReadOptimizedInt32();
        if (length == 0)
            return FullyOptimizableTypedArray;
        return new BitArray(ReadBytes((length + 7) / 8)) { Length = length };
    }
}
