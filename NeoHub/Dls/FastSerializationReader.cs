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

// Moved out of DSC.TLink into the Installer Console's DLS reader assembly: this is the deserializer
// for DSC's on-disk archive format (.com.vin / .sec.bin), i.e. install-file parsing, not wire protocol.
namespace NeoHub.Services.DLSProNet;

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

    // ---- view-layer (.vin) primitives ----------------------------------------------------
    // The ViewDevice archive (DlsViewDeviceReader) needs three shapes the option graph does not:
    // a BitArray (per-option read-only / hidden flags), a List<int> whose on-wire element width is
    // not fixed (the view index tables store small indices, so the writer may emit a ushort/short/
    // byte array where the .com.vin tables emit int32), and ReadObjectArray typed to string (a
    // validater's arg list). All only ever advance or materialize a plain value.

    /// <summary>
    /// Read a <c>BitArray</c>: a type tag, then for a non-null array an optimized bit length and
    /// <c>ceil(length/8)</c> packed bytes (length 0 = an empty array, no bytes). Mirrors
    /// SerializationReader.ReadBitArray / ReadOptimizedBitArray.
    /// </summary>
    internal BitArray? ReadBitArray()
    {
        var code = ReadTypeCode();
        if (code == SerializedType.NullType)
            return null;
        // Any non-null tag here is the BitArrayType marker; its body is the optimized bit array.
        int length = ReadOptimizedInt32();
        if (length == 0)
            return new BitArray(0);
        return new BitArray(ReadBytes((length + 7) / 8)) { Length = length };
    }

    /// <summary>
    /// Read a <c>List&lt;int&gt;</c> whose elements may have been written as any integer width
    /// (int / ushort / short / byte). Mirrors <see cref="ReadList{T}"/> but widens every element to
    /// int instead of casting the backing array, so a ushort-backed list does not throw.
    /// </summary>
    internal List<int>? ReadIntListAny()
    {
        var code = ReadTypeCode();
        return code switch
        {
            SerializedType.NullType => null,
            SerializedType.EmptyTypedArrayType => new List<int>(),
            SerializedType.Int32ArrayType => new List<int>(ReadInt32Array()!),
            SerializedType.UInt16ArrayType => new List<int>(Array.ConvertAll(ReadUInt16Array()!, x => (int)x)),
            SerializedType.Int16ArrayType => new List<int>(Array.ConvertAll(ReadInt16Array()!, x => (int)x)),
            SerializedType.ByteArrayType => new List<int>(Array.ConvertAll(ReadRawByteArray(), x => (int)x)),
            _ => throw new NotSupportedException($"Unsupported int-list element tag {code}."),
        };
    }

    /// <summary>
    /// Read a <c>ReadObjectArray(typeof(string))</c> / untyped <c>ReadObjectArray()</c> of strings: a
    /// type tag, then for a non-empty array the optimized object-array body (whose elements the view
    /// archive only ever writes as strings or nulls). Advances past a validater's arg list / a
    /// PhraseMapping's args; the strings themselves are not kept.
    /// </summary>
    internal string?[]? ReadObjectArrayStrings()
    {
        var code = ReadTypeCode();
        if (code == SerializedType.NullType)
            return null;
        if (code is SerializedType.EmptyObjectArrayType or SerializedType.EmptyTypedArrayType)
            return Array.Empty<string?>();
        return ReadOptimizedStringArray();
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

    // ---- option-graph advance primitives -------------------------------------------------
    // The .com.vin option graph (DlsDeviceOptionsReader) needs to advance past a few more
    // serializer shapes than the section-number map does: optimized DateTime, an owned-element
    // list (ReadList<T> for an IOwnedDataSerializable T, which has both a typed-array form and an
    // ObjectArray form whose elements are BinaryFormatter/MS-NRBF blobs), a Dictionary<int,string>,
    // and a char array. These only ever need to ADVANCE the stream (the type is known from the
    // option subtype), so none materializes a value.

    /// <summary>Advance past a 7-bit-length-prefixed string (also an MS-NRBF LengthPrefixedString).</summary>
    private void SkipLengthPrefixedString()
    {
        int length = ReadOptimizedInt32(); // read first: `Position += ReadOptimizedInt32()` would
        BaseStream.Position += length;      // capture Position before the read and drop the prefix byte
    }

    /// <summary>Advance past an LEB128 varint of any width.</summary>
    private void SkipVarint()
    {
        byte b;
        do { b = ReadByte(); } while ((b & 0x80) != 0);
    }

    /// <summary>
    /// Advance past an optimized DateTime (3-byte date vector; if the high bit of the vector is
    /// set, a trailing time/kind span follows).
    /// </summary>
    internal void SkipOptimizedDateTime()
    {
        int vector = ReadByte() | (ReadByte() << 8) | (ReadByte() << 16);
        if (((vector >> 23) & 1) == 0)
            return;

        byte b = (byte)(ReadByte() & 0xFC);
        if (b == 0)
        {
            ReadByte();
            return;
        }

        int timeVector = b | (ReadByte() << 8);
        bool hasTime = ((timeVector >> 2) & 1) != 0;
        bool hasSeconds = ((timeVector >> 3) & 1) != 0;
        bool hasMilliseconds = ((timeVector >> 4) & 1) != 0;
        bool hasDays = ((timeVector >> 1) & 1) != 0;
        if (hasMilliseconds) BaseStream.Position += 2;
        else if (hasSeconds && hasTime) BaseStream.Position += 1;
        if (hasDays) SkipVarint();
    }

    /// <summary>Advance past a char array (tag already not consumed: reads tag, flags, elements).</summary>
    internal void SkipCharArray()
    {
        var code = ReadTypeCode();
        if (code is SerializedType.NullType or SerializedType.EmptyTypedArrayType)
            return;
        BitArray? flags = ReadTypedArrayOptimizeFlags(code);
        int count = ReadOptimizedInt32();
        for (int i = 0; i < count; i++)
        {
            if (IsOptimized(flags, i)) SkipVarint();
            else ReadChar();
        }
    }

    /// <summary>
    /// Read a char array, materializing its chars. Consumes exactly the same bytes as
    /// <see cref="SkipCharArray"/> (optimized elements are the same varint a skip would drop), so the
    /// stream position is identical whether the caller keeps the chars or not.
    /// </summary>
    internal char[] ReadCharArray()
    {
        var code = ReadTypeCode();
        if (code is SerializedType.NullType or SerializedType.EmptyTypedArrayType)
            return Array.Empty<char>();
        BitArray? flags = ReadTypedArrayOptimizeFlags(code);
        int count = ReadOptimizedInt32();
        var array = new char[count];
        for (int i = 0; i < count; i++)
            array[i] = IsOptimized(flags, i) ? (char)ReadOptimizedUInt16() : ReadChar();
        return array;
    }

    /// <summary>
    /// Read a <c>Dictionary&lt;int,string&gt;</c> (key int-array then value string-array), materializing
    /// the pairs. Dispatches through the same typed-array readers as <see cref="SkipDictionaryIntString"/>,
    /// so it consumes the same bytes. Null values are dropped from the result.
    /// </summary>
    internal Dictionary<int, string> ReadDictionaryIntString()
    {
        var keyCode = ReadTypeCode();
        int[] keys = keyCode switch
        {
            SerializedType.NullType or SerializedType.EmptyTypedArrayType or SerializedType.EmptyObjectArrayType
                => Array.Empty<int>(),
            SerializedType.Int32ArrayType => ReadInt32Array() ?? Array.Empty<int>(),
            SerializedType.UInt16ArrayType => Array.ConvertAll(ReadUInt16Array() ?? Array.Empty<ushort>(), x => (int)x),
            SerializedType.Int16ArrayType => Array.ConvertAll(ReadInt16Array() ?? Array.Empty<short>(), x => (int)x),
            SerializedType.ByteArrayType => Array.ConvertAll(ReadRawByteArray(), x => (int)x),
            _ => throw new NotSupportedException($"Unsupported dictionary key-array tag {keyCode}."),
        };
        var values = ReadTaggedStringArray();
        var dict = new Dictionary<int, string>(keys.Length);
        for (int i = 0; i < keys.Length; i++)
        {
            var v = i < values.Length ? values[i] : null;
            if (v is not null) dict[keys[i]] = v;
        }
        return dict;
    }

    /// <summary>Advance past a <c>Dictionary&lt;int,string&gt;</c> (key int-array then value string-array).</summary>
    internal void SkipDictionaryIntString()
    {
        var keyCode = ReadTypeCode();
        switch (keyCode)
        {
            case SerializedType.NullType:
            case SerializedType.EmptyTypedArrayType:
            case SerializedType.EmptyObjectArrayType:
                break;
            case SerializedType.Int32ArrayType: ReadInt32Array(); break;
            case SerializedType.UInt16ArrayType: ReadUInt16Array(); break;
            case SerializedType.Int16ArrayType: ReadInt16Array(); break;
            case SerializedType.ByteArrayType: ReadRawByteArray(); break;
            default: throw new NotSupportedException($"Unsupported dictionary key-array tag {keyCode}.");
        }
        ReadTaggedStringArray();
    }

    /// <summary>
    /// Advance past a <c>ReadList&lt;T&gt;</c> of an owned-data element type. <paramref name="readElement"/>
    /// advances past one element. Handles both wire forms: the typed-array optimize forms and the
    /// ObjectArray form (whose elements are BinaryFormatter/MS-NRBF blobs).
    /// </summary>
    internal void SkipOwnedList(Action<FastSerializationReader> readElement)
    {
        var code = ReadTypeCode();
        switch (code)
        {
            case SerializedType.NullType:
            case SerializedType.EmptyTypedArrayType:
            case SerializedType.EmptyObjectArrayType:
                return;
            case SerializedType.ObjectArrayType:
                SkipOptimizedObjectArray(readElement);
                return;
            case SerializedType.NonOptimizedTypedArrayType:
            case SerializedType.FullyOptimizedTypedArrayType:
            case SerializedType.PartiallyOptimizedTypedArrayType:
                break;
            default:
                throw new NotSupportedException($"Unsupported owned-list tag {code}.");
        }

        BitArray? flags = ReadTypedArrayOptimizeFlags(code);
        int count = ReadOptimizedInt32();
        for (int i = 0; i < count; i++)
        {
            if (flags is null)
                ProcessObjectAdvance(ReadTypeCode(), readElement); // NonOptimized: a full object record
            else if (ReferenceEquals(flags, FullyOptimizableTypedArray) || !flags[i])
                readElement(this);                                  // Fully, or partial bit clear: owned data
            // partial bit set: element is null/default, no bytes
        }
    }

    // ReadOptimizedObjectArray(Type): an optimized count then per-element type-tagged records.
    private void SkipOptimizedObjectArray(Action<FastSerializationReader> readElement)
    {
        int count = ReadOptimizedInt32();
        for (int i = 0; i < count; i++)
        {
            var code = ReadTypeCode();
            switch (code)
            {
                case SerializedType.NullSequenceType:
                    i += ReadOptimizedInt32();
                    break;
                case SerializedType.DuplicateValueSequenceType:
                    ProcessObjectAdvance(ReadTypeCode(), readElement);
                    i += ReadOptimizedInt32();
                    break;
                case SerializedType.DBNullSequenceType:
                    i += ReadOptimizedInt32();
                    break;
                case SerializedType.NullType:
                    break;
                default:
                    ProcessObjectAdvance(code, readElement);
                    break;
            }
        }
    }

    // Byte-advancing port of SerializationReader.processObject for the tags the option graph emits.
    private void ProcessObjectAdvance(SerializedType code, Action<FastSerializationReader>? ownedElement)
    {
        if ((int)code < 128) { SkipVarint(); return; } // readTokenizedString

        switch (code)
        {
            // null / booleans / zero / one / minus-one / empty: no payload
            case SerializedType.NullType:
            case SerializedType.DBNullType:
            case SerializedType.BooleanTrueType:
            case SerializedType.BooleanFalseType:
            case SerializedType.ZeroByteType:
            case SerializedType.ZeroSByteType:
            case SerializedType.ZeroCharType:
            case SerializedType.ZeroDecimalType:
            case SerializedType.ZeroDoubleType:
            case SerializedType.ZeroSingleType:
            case SerializedType.ZeroInt16Type:
            case SerializedType.ZeroInt32Type:
            case SerializedType.ZeroInt64Type:
            case SerializedType.ZeroUInt16Type:
            case SerializedType.ZeroUInt32Type:
            case SerializedType.ZeroUInt64Type:
            case SerializedType.OneByteType:
            case SerializedType.OneSByteType:
            case SerializedType.OneCharType:
            case SerializedType.OneDecimalType:
            case SerializedType.OneDoubleType:
            case SerializedType.OneSingleType:
            case SerializedType.OneInt16Type:
            case SerializedType.OneInt32Type:
            case SerializedType.OneInt64Type:
            case SerializedType.OneUInt16Type:
            case SerializedType.OneUInt32Type:
            case SerializedType.OneUInt64Type:
            case SerializedType.MinusOneInt16Type:
            case SerializedType.MinusOneInt32Type:
            case SerializedType.MinusOneInt64Type:
            case SerializedType.EmptyStringType:
            case SerializedType.SingleSpaceType:
            case SerializedType.YStringType:
            case SerializedType.NStringType:
            case SerializedType.MinDateTimeType:
            case SerializedType.MaxDateTimeType:
            case SerializedType.ZeroTimeSpanType:
            case SerializedType.EmptyGuidType:
            case SerializedType.EmptyObjectArrayType:
                return;

            // optimized varints
            case SerializedType.OptimizedInt16Type:
            case SerializedType.OptimizedInt16NegativeType:
            case SerializedType.OptimizedUInt16Type:
            case SerializedType.OptimizedInt32Type:
            case SerializedType.OptimizedInt32NegativeType:
            case SerializedType.OptimizedUInt32Type:
            case SerializedType.OptimizedInt64Type:
            case SerializedType.OptimizedInt64NegativeType:
            case SerializedType.OptimizedUInt64Type:
            case SerializedType.OptimizedTimeSpanType:
                SkipVarint();
                return;

            // fixed-width primitives (and DateTime/TimeSpan ticks, Guid, BitVector32)
            case SerializedType.ByteType:
            case SerializedType.SByteType:
                BaseStream.Position += 1; return;
            case SerializedType.Int16Type:
            case SerializedType.UInt16Type:
                BaseStream.Position += 2; return;
            case SerializedType.Int32Type:
            case SerializedType.UInt32Type:
            case SerializedType.SingleType:
            case SerializedType.BitVector32Type:
                BaseStream.Position += 4; return;
            case SerializedType.Int64Type:
            case SerializedType.UInt64Type:
            case SerializedType.DoubleType:
            case SerializedType.DateTimeType:
            case SerializedType.TimeSpanType:
                BaseStream.Position += 8; return;
            case SerializedType.GuidType:
                BaseStream.Position += 16; return;

            case SerializedType.CharType:
            case SerializedType.SingleCharStringType:
                ReadChar(); return;
            case SerializedType.OptimizedDateTimeType:
                SkipOptimizedDateTime(); return;
            case SerializedType.ObjectArrayType:
                SkipOptimizedObjectArray(ownedElement ?? (_ =>
                    throw new NotSupportedException("Owned object array without element reader."))); return;
            case SerializedType.SingleInstanceType:
                if (ownedElement is null)
                    throw new NotSupportedException("SingleInstance object without element reader.");
                ownedElement(this); return;
            case SerializedType.OtherType:
                SkipBinaryFormatterObject(); return;

            default:
                throw new NotSupportedException($"Unsupported object tag {code}.");
        }
    }

    /// <summary>
    /// Advance past one BinaryFormatter (MS-NRBF) object graph, leaving the stream positioned
    /// immediately after its MessageEnd record. The graph is read (not interpreted) — no type is
    /// loaded and no code runs. (The alternative, <c>System.Formats.Nrbf.NrbfDecoder</c>, would do
    /// the same read-only advance without this hand-rolled walker, at the cost of a NuGet dependency.)
    /// </summary>
    internal void SkipBinaryFormatterObject()
    {
        // PrimitiveTypeEnumeration: fixed widths; 'c' = char (ReadChar), 's' = length-prefixed string.
        var classes = new Dictionary<int, (byte binaryType, byte primType)[]>();

        void SkipPrimitive(byte primitiveType)
        {
            switch (primitiveType)
            {
                case 1: case 2: case 10: BaseStream.Position += 1; break;          // Boolean/Byte/SByte
                case 7: case 14: BaseStream.Position += 2; break;                   // Int16/UInt16
                case 8: case 15: case 11: BaseStream.Position += 4; break;          // Int32/UInt32/Single
                case 9: case 16: case 6: case 12: case 13: BaseStream.Position += 8; break; // Int64/UInt64/Double/TimeSpan/DateTime
                case 3: ReadChar(); break;                                          // Char
                case 5: case 18: SkipLengthPrefixedString(); break;                 // Decimal (string)/String
                case 17: break;                                                     // Null
                default: throw new NotSupportedException($"NRBF primitive type {primitiveType}.");
            }
        }

        (byte, byte)[] ReadMemberTypeInfo(int memberCount)
        {
            var binaryTypes = new byte[memberCount];
            for (int i = 0; i < memberCount; i++) binaryTypes[i] = ReadByte();
            var schema = new (byte, byte)[memberCount];
            for (int i = 0; i < memberCount; i++)
            {
                byte bt = binaryTypes[i];
                byte prim = 0;
                switch (bt)
                {
                    case 0: prim = ReadByte(); break;                 // Primitive + PrimitiveTypeEnum
                    case 3: SkipLengthPrefixedString(); break;        // SystemClass name
                    case 4: SkipLengthPrefixedString(); BaseStream.Position += 4; break; // Class name + libraryId
                    case 7: prim = ReadByte(); break;                 // PrimitiveArray + PrimitiveTypeEnum
                    // 1 String, 2 Object, 5 ObjectArray, 6 StringArray: no extra
                }
                schema[i] = (bt, prim);
            }
            return schema;
        }

        (int objectId, int memberCount) ReadClassInfo()
        {
            int objectId = ReadInt32();
            SkipLengthPrefixedString();         // class name
            int memberCount = ReadInt32();
            for (int i = 0; i < memberCount; i++) SkipLengthPrefixedString();
            return (objectId, memberCount);
        }

        void SkipMemberValues((byte binaryType, byte primType)[] schema)
        {
            foreach (var (binaryType, primType) in schema)
            {
                if (binaryType == 0) SkipPrimitive(primType); // inline primitive
                else ReadRecord();                            // nested record
            }
        }

        bool ReadRecord()
        {
            byte recordType = ReadByte();
            switch (recordType)
            {
                case 0: BaseStream.Position += 16; break;                          // SerializationHeader
                case 12: ReadInt32(); SkipLengthPrefixedString(); break;           // BinaryLibrary
                case 4: // SystemClassWithMembersAndTypes
                case 5: // ClassWithMembersAndTypes
                {
                    var (objectId, memberCount) = ReadClassInfo();
                    var schema = ReadMemberTypeInfo(memberCount);
                    if (recordType == 5) BaseStream.Position += 4;                 // libraryId
                    classes[objectId] = schema;
                    SkipMemberValues(schema);
                    break;
                }
                case 1: // ClassWithId
                {
                    ReadInt32();
                    int metadataId = ReadInt32();
                    SkipMemberValues(classes[metadataId]);
                    break;
                }
                case 6: ReadInt32(); SkipLengthPrefixedString(); break;            // BinaryObjectString
                case 8: SkipPrimitive(ReadByte()); break;                          // MemberPrimitiveTyped
                case 9: ReadInt32(); break;                                        // MemberReference
                case 10: break;                                                    // ObjectNull
                case 13: ReadByte(); break;                                        // ObjectNullMultiple256
                case 14: ReadInt32(); break;                                       // ObjectNullMultiple
                case 15: // ArraySinglePrimitive
                {
                    ReadInt32();
                    int length = ReadInt32();
                    byte primType = ReadByte();
                    for (int i = 0; i < length; i++) SkipPrimitive(primType);
                    break;
                }
                case 16: // ArraySingleObject
                case 17: // ArraySingleString
                {
                    ReadInt32();
                    int length = ReadInt32();
                    int read = 0;
                    while (read < length)
                    {
                        byte next = PeekByte();
                        if (next == 13) { ReadByte(); read += ReadByte(); }
                        else if (next == 14) { ReadByte(); read += ReadInt32(); }
                        else { ReadRecord(); read++; }
                    }
                    break;
                }
                case 11: return true;                                              // MessageEnd
                default: throw new NotSupportedException($"NRBF record {recordType}.");
            }
            return false;
        }

        while (!ReadRecord()) { }
    }

    private byte PeekByte()
    {
        long pos = BaseStream.Position;
        byte value = ReadByte();
        BaseStream.Position = pos;
        return value;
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
