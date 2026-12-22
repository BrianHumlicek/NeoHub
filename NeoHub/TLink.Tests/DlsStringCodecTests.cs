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

using System.Collections.Generic;
using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Exercises the string value codec: each encoding kind decodes its bytes, and the round-trip kinds
/// (code page, IPv4, BCD) encode back. All data is synthetic.
/// </summary>
public class DlsStringCodecTests
{
    [Fact]
    public void IPv4_decodes_dotted_quad()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.IPv4 };
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 192, 168, 1, 50 }, enc, out var text));
        Assert.Equal("192.168.1.50", text);
    }

    [Fact]
    public void IPv4_rejects_wrong_length()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.IPv4 };
        Assert.False(DlsStringCodec.TryDecode(new byte[] { 1, 2, 3 }, enc, out _));
    }

    [Fact]
    public void Bcd_decodes_digits_and_stops_at_pad()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.Bcd };
        // 12 3F -> "123" then the 0xF low nibble is pad and ends the run.
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x12, 0x3F }, enc, out var text));
        Assert.Equal("123", text);
    }

    [Fact]
    public void CodePage_ascii_decodes_and_trims_pad()
    {
        var enc = DlsStringEncoding.ForCodePage(20127); // US-ASCII
        // "ABC" then two space pad bytes.
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x41, 0x42, 0x43, 0x20, 0x20 }, enc, out var text));
        Assert.Equal("ABC", text);
    }

    [Fact]
    public void Number_decodes_via_value_codec()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.Number, NumberType = DlsNumberType.UInt16Type };
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x01, 0x02 }, enc, out var text)); // big-endian 0x0102
        Assert.Equal("258", text);
    }

    [Fact]
    public void LookupNumber_maps_value_to_label()
    {
        var enc = new DlsStringEncoding
        {
            Kind = DlsEncodingKind.LookupNumber,
            NumberType = DlsNumberType.ByteType,
            Lookup = new Dictionary<int, string> { [2] = "Away" },
        };
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x02 }, enc, out var text));
        Assert.Equal("Away", text);
    }

    [Fact]
    public void DscSpecial_maps_bytes_through_table()
    {
        var enc = new DlsStringEncoding
        {
            Kind = DlsEncodingKind.DscSpecial,
            SpecialBytes = new byte[] { 0x01, 0x02, 0x03 },
            SpecialChars = new[] { 'X', 'Y', 'Z' },
        };
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x03, 0x01, 0x02 }, enc, out var text));
        Assert.Equal("ZXY", text);
    }

    [Fact]
    public void Mixed_concatenates_segment_decodes()
    {
        var enc = new DlsStringEncoding
        {
            Kind = DlsEncodingKind.Mixed,
            Mixed = new[]
            {
                new DlsMixedSegment(4, 15, new DlsStringEncoding { Kind = DlsEncodingKind.IPv4 }),
                new DlsMixedSegment(1, 3, new DlsStringEncoding { Kind = DlsEncodingKind.Number, NumberType = DlsNumberType.ByteType }),
            },
        };
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 10, 0, 0, 1, 0x05 }, enc, out var text));
        Assert.Equal("10.0.0.15", text);
    }

    [Fact]
    public void DscUnicode_decodes_utf16_little_endian_and_trims_pad()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.DscUnicode };
        // "AB" in UTF-16LE (41 00 42 00) then a space pad unit (20 00).
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x41, 0x00, 0x42, 0x00, 0x20, 0x00 }, enc, out var text));
        Assert.Equal("AB", text);
    }

    [Fact]
    public void FirmwareHex_falls_back_to_hex()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.FirmwareHex };
        Assert.False(DlsStringCodec.TryDecode(new byte[] { 0x54, 0x01 }, enc, out _));
    }

    [Theory]
    [InlineData("192.168.0.1", new byte[] { 192, 168, 0, 1 })]
    public void IPv4_round_trips(string text, byte[] expected)
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.IPv4 };
        var bytes = DlsStringCodec.Encode(text, enc);
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void Bcd_encode_pads_trailing_nibble()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.Bcd };
        var bytes = DlsStringCodec.Encode("123", enc);
        Assert.Equal(new byte[] { 0x12, 0x3F }, bytes);
    }

    [Fact]
    public void CodePage_encode_round_trips_ascii()
    {
        var enc = DlsStringEncoding.ForCodePage(20127);
        var bytes = DlsStringCodec.Encode("ABC", enc);
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, bytes);
    }

    [Fact]
    public void Exotic_kinds_do_not_encode()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.DscUnicode };
        Assert.Null(DlsStringCodec.Encode("x", enc));
        Assert.False(DlsStringCodec.CanEncode(enc));
    }
}
