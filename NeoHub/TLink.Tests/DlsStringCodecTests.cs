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
    public void Versions_are_shown_as_DLS_formats_them_and_cannot_be_written()
    {
        AssertShown(DlsEncodingKind.FirmwareHex, new byte[] { 1, 30, 0, 5 }, "1.30.0.05");
        AssertShown(DlsEncodingKind.FirmwareBcd, new byte[] { 0x05, 0x41, 0x00, 0x17 }, "5.41.0.17");
        AssertShown(DlsEncodingKind.HardwareBcd, new byte[] { 0x06, 0x21 }, "UA621");

        static void AssertShown(DlsEncodingKind kind, byte[] bytes, string expected)
        {
            var enc = new DlsStringEncoding { Kind = kind };
            Assert.True(DlsStringCodec.TryDecode(bytes, enc, out var text));
            Assert.Equal(expected, text);
            Assert.False(DlsStringCodec.CanEncode(enc));
            Assert.Null(DlsStringCodec.Encode(text, enc, bytes.Length));
        }
    }

    [Theory]
    [InlineData("192.168.0.1", new byte[] { 192, 168, 0, 1 })]
    public void IPv4_round_trips(string text, byte[] expected)
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.IPv4 };
        var bytes = DlsStringCodec.Encode(text, enc, 4);
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void Bcd_encode_pads_trailing_nibble()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.Bcd };
        var bytes = DlsStringCodec.Encode("123", enc, 2);
        Assert.Equal(new byte[] { 0x12, 0x3F }, bytes);
    }

    [Fact]
    public void CodePage_encode_round_trips_ascii()
    {
        var enc = DlsStringEncoding.ForCodePage(20127);
        var bytes = DlsStringCodec.Encode("ABC", enc, 3);
        Assert.Equal(new byte[] { 0x41, 0x42, 0x43 }, bytes);
    }

    [Fact]
    public void DscUnicode_label_is_padded_to_its_field()
    {
        var enc = new DlsStringEncoding { Kind = DlsEncodingKind.DscUnicode, Pad = ' ' };
        Assert.Equal(new byte[] { 0x48, 0, 0x69, 0, 0x20, 0 }, DlsStringCodec.Encode("Hi", enc, 6));
        Assert.Null(DlsStringCodec.Encode("Long", enc, 6));
    }

    [Fact]
    public void Text_uses_the_options_own_padding()
    {
        var nul = new DlsStringEncoding { Kind = DlsEncodingKind.CodePage, CodePage = 20127, Pad = '\0' };
        Assert.Equal(new byte[] { 0x41, 0, 0 }, DlsStringCodec.Encode("A", nul, 3));
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x41, 0, 0x42 }, nul, out var text));
        Assert.Equal("A", text); // stale bytes after the terminator are not text

        var left = new DlsStringEncoding { Kind = DlsEncodingKind.Bcd, Pad = '0', PadLeft = true };
        Assert.Equal(new byte[] { 0x01, 0x23 }, DlsStringCodec.Encode("123", left, 2));
    }

    [Fact]
    public void Fixed_length_digits_must_fill_the_field()
    {
        var even = new DlsStringEncoding { Kind = DlsEncodingKind.Bcd, Pad = '0', FixedLength = true };
        Assert.Null(DlsStringCodec.Encode("123", even, 2));
        Assert.Equal(new byte[] { 0x12, 0x30 }, DlsStringCodec.Encode("1230", even, 2));
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x12, 0x30 }, even, out var text));
        Assert.Equal("1230", text);

        var odd = even with { Pad = 'F', OddLength = true };
        Assert.Equal(new byte[] { 0x12, 0x3F }, DlsStringCodec.Encode("123", odd, 2));
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x12, 0x3F }, odd, out text));
        Assert.Equal("123", text);
    }

    [Fact]
    public void A_character_the_code_page_lacks_is_refused_not_replaced()
    {
        Assert.Null(DlsStringCodec.Encode("é", DlsStringEncoding.ForCodePage(20127), 4));
    }

    [Fact]
    public void Number_text_uses_its_format_and_range()
    {
        var hex = new DlsStringEncoding { Kind = DlsEncodingKind.Number, NumberType = DlsNumberType.ByteType, NumberStyle = 515, NumberFormat = "X2" };
        Assert.True(DlsStringCodec.TryDecode(new byte[] { 0x0A }, hex, out var text));
        Assert.Equal("0A", text);
        Assert.Equal(new byte[] { 0x1F }, DlsStringCodec.Encode("1F", hex, 1));
        Assert.Null(DlsStringCodec.Encode("1FF", hex, 1));
    }
}
