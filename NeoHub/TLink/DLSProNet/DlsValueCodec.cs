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

using System.Text;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// How a numeric (or selection) option's value is laid out in its section bytes: width,
/// endianness, and encoding. Values match the DLS client's <c>NumberType</c> byte enum, which the
/// <c>.com.vin</c> option record stores verbatim, so a stored byte casts straight to this.
/// </summary>
public enum DlsNumberType : byte
{
    UnknownType = 0,
    ByteType,
    SByteType,
    UInt16Type,                 // big-endian
    Int16Type,                  // big-endian
    UInt32Type,                 // big-endian
    Int32Type,                  // big-endian
    UInt64Type,                 // unsupported by the codec (DLS stores no value for these)
    Int64Type,                  // unsupported
    LittleEndianUInt16Type,
    LittleEndianInt16Type,
    LittleEndianUInt32Type,
    LittleEndianInt32Type,
    LittleEndianUInt64Type,     // unsupported
    LittleEndianInt64Type,      // unsupported
    AnsiEncodedNumberType,      // ASCII digits in a 4-byte field, 0xFF-padded
    AnsiEncoded5ByteNumberType, // ASCII digits in a 5-byte field, 0xFF-padded
    LittleEndianUInt32CodeType, // little-endian uint32 with a display "code" transform
}

/// <summary>
/// Decodes/encodes a numeric option value to and from its raw section bytes, per
/// <see cref="DlsNumberType"/>. Re-expresses the DLS client's
/// <c>DeviceNumberOption.GetByteValue</c>/<c>SetByteValue</c> (shared by selection and function
/// options, whose stored value is a number). Used to show a decoded value beside the raw bytes and
/// to turn an entered value back into bytes for a write.
/// </summary>
/// <remarks>
/// The 64-bit and Unknown types have no defined byte size in the DLS codec (it treats their value
/// as absent), so this codec reports them as unsupported rather than guessing. ANSI digits are the
/// same in ASCII and code page 1252, so ASCII is used to avoid a code-page provider dependency.
/// </remarks>
public static class DlsValueCodec
{
    /// <summary>Byte width of a value of this type, or 0 when the type carries no value.</summary>
    public static int ByteSize(DlsNumberType type) => type switch
    {
        DlsNumberType.ByteType or DlsNumberType.SByteType => 1,
        DlsNumberType.UInt16Type or DlsNumberType.Int16Type
            or DlsNumberType.LittleEndianUInt16Type or DlsNumberType.LittleEndianInt16Type => 2,
        DlsNumberType.UInt32Type or DlsNumberType.Int32Type
            or DlsNumberType.LittleEndianUInt32Type or DlsNumberType.LittleEndianInt32Type
            or DlsNumberType.LittleEndianUInt32CodeType => 4,
        DlsNumberType.AnsiEncodedNumberType => 4,
        DlsNumberType.AnsiEncoded5ByteNumberType => 5,
        _ => 0,
    };

    /// <summary>Whether this codec can decode/encode a value of this type.</summary>
    public static bool IsSupported(DlsNumberType type) => ByteSize(type) != 0;

    /// <summary>
    /// Decode section bytes to a value. Returns false (with <paramref name="value"/> = 0) for an
    /// unsupported type or a length that does not match the type's width (the ANSI types accept any
    /// length). The value is returned as a long so unsigned 32-bit values are represented exactly.
    /// </summary>
    public static bool TryDecode(byte[] bytes, DlsNumberType type, out long value)
    {
        value = 0;
        if (bytes is null) return false;

        int size = ByteSize(type);
        if (size == 0) return false;

        bool ansi = type is DlsNumberType.AnsiEncodedNumberType or DlsNumberType.AnsiEncoded5ByteNumberType;
        if (!ansi && bytes.Length != size) return false;
        if (bytes.Length == 0) return false;

        switch (type)
        {
            case DlsNumberType.ByteType:
                value = bytes[0];
                return true;
            case DlsNumberType.SByteType:
                value = (sbyte)bytes[0];
                return true;

            case DlsNumberType.UInt16Type:
                value = (ushort)((bytes[0] << 8) | bytes[1]);
                return true;
            case DlsNumberType.Int16Type:
                value = (short)((bytes[0] << 8) | bytes[1]);
                return true;
            case DlsNumberType.LittleEndianUInt16Type:
                value = (ushort)(bytes[0] | (bytes[1] << 8));
                return true;
            case DlsNumberType.LittleEndianInt16Type:
                value = (short)(bytes[0] | (bytes[1] << 8));
                return true;

            case DlsNumberType.UInt32Type:
                value = BigEndianU32(bytes);
                return true;
            case DlsNumberType.Int32Type:
                value = unchecked((int)BigEndianU32(bytes));
                return true;
            case DlsNumberType.LittleEndianUInt32Type:
                value = LittleEndianU32(bytes);
                return true;
            case DlsNumberType.LittleEndianInt32Type:
                value = unchecked((int)LittleEndianU32(bytes));
                return true;

            case DlsNumberType.LittleEndianUInt32CodeType:
                value = DecodeCode(unchecked((int)LittleEndianU32(bytes)));
                return true;

            case DlsNumberType.AnsiEncodedNumberType:
            case DlsNumberType.AnsiEncoded5ByteNumberType:
                return TryDecodeAnsi(bytes, out value);

            default:
                return false;
        }
    }

    /// <summary>
    /// Encode a value to its section bytes, or null for an unsupported type (or an ANSI value whose
    /// digits do not fit the field). Mirrors the DLS client's encode with a zero digit-count (the
    /// "code" type then encodes as a plain little-endian uint32, as the client's own value path does).
    /// </summary>
    public static byte[]? Encode(long value, DlsNumberType type)
    {
        uint v = unchecked((uint)value);
        switch (type)
        {
            case DlsNumberType.ByteType:
            case DlsNumberType.SByteType:
                return new[] { (byte)value };

            case DlsNumberType.UInt16Type:
            case DlsNumberType.Int16Type:
                return new[] { (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF) };
            case DlsNumberType.LittleEndianUInt16Type:
            case DlsNumberType.LittleEndianInt16Type:
                return new[] { (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF) };

            case DlsNumberType.UInt32Type:
            case DlsNumberType.Int32Type:
                return new[]
                {
                    (byte)((v >> 24) & 0xFF), (byte)((v >> 16) & 0xFF),
                    (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF),
                };
            case DlsNumberType.LittleEndianUInt32Type:
            case DlsNumberType.LittleEndianInt32Type:
            case DlsNumberType.LittleEndianUInt32CodeType:
                return new[]
                {
                    (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF),
                    (byte)((v >> 16) & 0xFF), (byte)((v >> 24) & 0xFF),
                };

            case DlsNumberType.AnsiEncodedNumberType:
                return EncodeAnsi(value, 4);
            case DlsNumberType.AnsiEncoded5ByteNumberType:
                return EncodeAnsi(value, 5);

            default:
                return null;
        }
    }

    /// <summary>As <see cref="Encode"/>, but null when the value is out of the type's range.</summary>
    public static byte[]? EncodeExact(long value, DlsNumberType type) =>
        Encode(value, type) is { } bytes && TryDecode(bytes, type, out var stored) && stored == value ? bytes : null;

    private static uint BigEndianU32(byte[] b) =>
        (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]);

    private static uint LittleEndianU32(byte[] b) =>
        (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));

    // The "code" transform the DLS client applies when decoding a LittleEndianUInt32Code value: a
    // 6-digit field whose top digit(s) flag a shorter effective value. 0xFFFFFFFF (-1 as int) is the
    // "unset" marker. The display format the client derives from this is not needed for the number.
    private static long DecodeCode(int result)
    {
        if (result == -1)
            return 11184810;          // the client's "X6" sentinel value
        int bucket = result / 100000;
        return bucket switch
        {
            11 => result % 10000,
            10 => result % 100000,
            _ => result,
        };
    }

    private static bool TryDecodeAnsi(byte[] bytes, out long value)
    {
        // ASCII digits, padded with 0xFF. Take the leading digit bytes and parse.
        int end = 0;
        while (end < bytes.Length && bytes[end] != 0xFF) end++;
        var text = Encoding.ASCII.GetString(bytes, 0, end);
        return long.TryParse(text, out value);
    }

    private static byte[]? EncodeAnsi(long value, int size)
    {
        var digits = Encoding.ASCII.GetBytes(value.ToString());
        if (digits.Length > size) return null; // does not fit the fixed field
        var field = new byte[size];
        Array.Fill(field, (byte)0xFF);
        Array.Copy(digits, field, digits.Length);
        return field;
    }
}
