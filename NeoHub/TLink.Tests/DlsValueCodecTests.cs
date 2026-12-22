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
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>Exercises the numeric value codec: byte order, encodings, round-trips, unsupported types.</summary>
public class DlsValueCodecTests
{
    [Theory]
    [InlineData(DlsNumberType.ByteType, new byte[] { 0x2A }, 42)]
    [InlineData(DlsNumberType.SByteType, new byte[] { 0xFF }, -1)]
    [InlineData(DlsNumberType.UInt16Type, new byte[] { 0x01, 0x02 }, 0x0102)]           // big-endian
    [InlineData(DlsNumberType.LittleEndianUInt16Type, new byte[] { 0x01, 0x02 }, 0x0201)]
    [InlineData(DlsNumberType.Int16Type, new byte[] { 0xFF, 0xFE }, -2)]                 // big-endian signed
    [InlineData(DlsNumberType.UInt32Type, new byte[] { 0x00, 0x00, 0x01, 0x00 }, 256)]   // big-endian
    [InlineData(DlsNumberType.LittleEndianUInt32Type, new byte[] { 0x00, 0x01, 0x00, 0x00 }, 256)]
    public void Decodes_with_correct_byte_order(DlsNumberType type, byte[] bytes, long expected)
    {
        Assert.True(DlsValueCodec.TryDecode(bytes, type, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(DlsNumberType.ByteType, 42)]
    [InlineData(DlsNumberType.SByteType, -1)]
    [InlineData(DlsNumberType.UInt16Type, 0x0102)]
    [InlineData(DlsNumberType.LittleEndianUInt16Type, 0x0201)]
    [InlineData(DlsNumberType.Int16Type, -2)]
    [InlineData(DlsNumberType.UInt32Type, 70000)]
    [InlineData(DlsNumberType.LittleEndianUInt32Type, 70000)]
    [InlineData(DlsNumberType.LittleEndianInt32Type, -5)]
    public void Encode_then_decode_round_trips(DlsNumberType type, long value)
    {
        var bytes = DlsValueCodec.Encode(value, type);
        Assert.NotNull(bytes);
        Assert.Equal(DlsValueCodec.ByteSize(type), bytes!.Length);
        Assert.True(DlsValueCodec.TryDecode(bytes, type, out var round));
        Assert.Equal(value, round);
    }

    [Fact]
    public void UInt32_big_endian_represents_full_unsigned_range()
    {
        // 0xFFFFFFFF decodes to 4294967295 (not -1) for the unsigned type.
        Assert.True(DlsValueCodec.TryDecode(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF },
            DlsNumberType.UInt32Type, out var value));
        Assert.Equal(4294967295L, value);
    }

    [Fact]
    public void Ansi_encodes_digits_and_pads_with_0xFF()
    {
        var bytes = DlsValueCodec.Encode(12, DlsNumberType.AnsiEncodedNumberType);
        Assert.Equal(new byte[] { (byte)'1', (byte)'2', 0xFF, 0xFF }, bytes);

        Assert.True(DlsValueCodec.TryDecode(bytes!, DlsNumberType.AnsiEncodedNumberType, out var value));
        Assert.Equal(12, value);
    }

    [Fact]
    public void Ansi_value_that_does_not_fit_the_field_is_rejected()
    {
        Assert.Null(DlsValueCodec.Encode(12345, DlsNumberType.AnsiEncodedNumberType)); // 5 digits > 4 bytes
    }

    [Fact]
    public void Unsupported_types_report_zero_size_and_fail_cleanly()
    {
        Assert.False(DlsValueCodec.IsSupported(DlsNumberType.UInt64Type));
        Assert.Equal(0, DlsValueCodec.ByteSize(DlsNumberType.UnknownType));
        Assert.False(DlsValueCodec.TryDecode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 },
            DlsNumberType.UInt64Type, out _));
        Assert.Null(DlsValueCodec.Encode(1, DlsNumberType.Int64Type));
    }

    [Fact]
    public void Length_mismatch_is_rejected_for_fixed_width_types()
    {
        Assert.False(DlsValueCodec.TryDecode(new byte[] { 0x01 }, DlsNumberType.UInt16Type, out _));
    }
}
