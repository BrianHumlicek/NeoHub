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
using System.Linq;
using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// The one text value an option shows and takes, against the bytes the panel stores for it. Synthetic data.
/// </summary>
public class DlsOptionValueCodecTests
{
    private static readonly OptionId Id = new() { CategoryId = 1, TypeId = 1 };

    private static OptionSectionMap Map(byte length, byte[]? mask = null, params DlsByteTransform[] transforms) => new()
    {
        Option = Id,
        Sections = new[] { new MappedSection { SectionNumbers = new ushort[] { 1 }, Length = length, Mask = mask } },
        Transforms = transforms,
    };

    private static DlsOption Typed(DlsOptionDataType type) => new() { Option = Id, DataType = type };

    private static void AssertBoth(DlsOptionValueCodec codec, byte[] bytes, string text)
    {
        Assert.Equal(text, codec.Decode(bytes));
        Assert.Equal(bytes, codec.Encode(text, out var problem));
        Assert.Null(problem);
    }

    [Fact]
    public void Plain_bool_is_one_for_on()
    {
        var codec = new DlsOptionValueCodec(Map(1), Typed(DlsOptionDataType.Bool));
        Assert.Equal(DlsValueKind.Toggle, codec.Kind);
        AssertBoth(codec, new byte[] { 1 }, "true");
        AssertBoth(codec, new byte[] { 0 }, "false");
    }

    [Fact]
    public void Bit_masked_bool_ignores_its_neighbours()
    {
        var codec = new DlsOptionValueCodec(Map(2, new byte[] { 0, 0x10 }), Typed(DlsOptionDataType.Bool));
        AssertBoth(codec, new byte[] { 0, 0x10 }, "true");
        Assert.Equal("false", codec.Decode(new byte[] { 0xFF, 0xEF }));
    }

    [Fact]
    public void Bool_with_its_own_states_can_be_on_at_zero()
    {
        var option = Typed(DlsOptionDataType.Bool) with { BoolStates = new(new byte[] { 0, 0 }, new byte[] { 0xAA, 0xAA }, true) };
        var codec = new DlsOptionValueCodec(Map(2), option);
        AssertBoth(codec, new byte[] { 0, 0 }, "true");
        AssertBoth(codec, new byte[] { 0xAA, 0xAA }, "false");
        Assert.Equal("true", codec.Decode(new byte[] { 0x12, 0x34 }));
    }

    [Fact]
    public void Masked_number_is_shifted_and_range_checked()
    {
        var option = Typed(DlsOptionDataType.UInt) with { NumberType = DlsNumberType.ByteType };
        var codec = new DlsOptionValueCodec(Map(1, new byte[] { 0x70 }), option);
        Assert.Equal("5", codec.Decode(new byte[] { 0xDF }));
        Assert.Equal(new byte[] { 0x50 }, codec.Encode("5", out _));
        Assert.Null(codec.Encode("8", out var problem));
        Assert.NotNull(problem);
        Assert.Null(codec.Encode("256", out _));
    }

    [Fact]
    public void Choice_goes_through_the_substitution_table()
    {
        var table = new DlsByteTransform
        {
            Kind = DlsByteTransformKind.Substitute,
            From = new[] { new byte[] { 0, 1 } },
            To = new[] { new byte[] { 0x10, 0x25 } },
        };
        var option = Typed(DlsOptionDataType.Selection) with { NumberType = DlsNumberType.ByteType };
        var codec = new DlsOptionValueCodec(Map(1, new byte[] { 0xFF }, table), option,
            new DlsValueChoice[] { new("0", "First"), new("1", "Second") });
        Assert.Equal(DlsValueKind.Choice, codec.Kind);
        AssertBoth(codec, new byte[] { 0x25 }, "1");
        Assert.Null(codec.Decode(new byte[] { 0x99 })); // not reported as some other choice
    }

    [Fact]
    public void Bit_and_byte_string_transforms_reverse()
    {
        var bits = new DlsByteTransform { Kind = DlsByteTransformKind.Bits, BitIndexes = new ushort[] { 7, 0 } };
        Assert.Equal(new byte[] { 0x80 }, Map(1, null, bits).ToSectionBytes(new byte[] { 1 }));
        Assert.Equal(new byte[] { 2 }, Map(1, null, bits).ToValue(new byte[] { 1 }));

        var bytes = new DlsByteTransform
        {
            Kind = DlsByteTransformKind.Bytes,
            From = new[] { new byte[] { 0 }, new byte[] { 1 } },
            To = new[] { new byte[] { 1, 2 }, new byte[] { 3, 4 } },
        };
        var map = Map(2, null, bytes);
        Assert.Equal(1, map.ValueLength);
        Assert.Equal(new byte[] { 3, 4 }, map.ToSectionBytes(new byte[] { 1 }));
        Assert.Equal(new byte[] { 0 }, map.ToValue(new byte[] { 1, 2 }));
    }

    [Fact]
    public void Lookup_text_is_a_choice()
    {
        var option = Typed(DlsOptionDataType.Ascii) with
        {
            Encoding = new DlsStringEncoding
            {
                Kind = DlsEncodingKind.LookupNumber,
                NumberType = DlsNumberType.ByteType,
                Lookup = new Dictionary<int, string> { [2] = "Away", [1] = "Stay" },
            },
        };
        var codec = new DlsOptionValueCodec(Map(1), option);
        Assert.Equal(new[] { "Stay", "Away" }, codec.Choices.Select(c => c.Label));
        AssertBoth(codec, new byte[] { 2 }, "Away");
        Assert.Null(codec.Decode(new byte[] { 9 }));
    }

    [Fact]
    public void Text_says_why_it_cannot_be_written()
    {
        var option = Typed(DlsOptionDataType.Ascii) with
        {
            Encoding = new DlsStringEncoding { Kind = DlsEncodingKind.DscUnicode, Pad = ' ' },
        };
        var codec = new DlsOptionValueCodec(Map(6), option);
        Assert.Equal(3, codec.MaxChars);
        AssertBoth(codec, new byte[] { 0x48, 0, 0x69, 0, 0x20, 0 }, "Hi");
        AssertBoth(codec, new byte[] { 0x20, 0, 0x20, 0, 0x20, 0 }, "");
        Assert.Null(codec.Encode("Long", out var problem));
        Assert.Equal("Enter at most 3 characters.", problem);
    }

    // Layout words in the .com.vin form: start (6 bits), length-1 (3 bits) per field, then flags.
    [Fact]
    public void Date_and_time_fields_are_unpacked()
    {
        // month, day, year, one byte each
        var date = Typed(DlsOptionDataType.DateTime) with { DateTimeFormat = new(0x1C8701D0, 0, new byte[3]) };
        var codec = new DlsOptionValueCodec(Map(3), date);
        Assert.Equal(DlsValueKind.Date, codec.Kind);
        AssertBoth(codec, new byte[] { 12, 23, 26 }, "2026-12-23");
        AssertBoth(codec, new byte[] { 0, 0, 0 }, "");
        Assert.Null(codec.Decode(new byte[] { 13, 1, 26 }));

        // hour, minute, one byte each
        var time = Typed(DlsOptionDataType.DateTime) with { DateTimeFormat = new(0, 0x070391C0, null) };
        codec = new DlsOptionValueCodec(Map(2), time);
        Assert.Equal(DlsValueKind.Time, codec.Kind);
        // Blazor hands a time field's value over with seconds.
        Assert.Equal(new byte[] { 7, 45 }, codec.Encode("07:45:00", out _));
        Assert.Equal("07:45", codec.Normalize("07:45:00"));
        Assert.Null(codec.Encode("07:45:30", out _));
        AssertBoth(codec, new byte[] { 23, 59 }, "23:59");
        Assert.Null(codec.Encode("", out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void Unknown_type_falls_back_to_bytes()
    {
        var codec = new DlsOptionValueCodec(Map(2), null);
        Assert.Equal(DlsValueKind.Bytes, codec.Kind);
        AssertBoth(codec, new byte[] { 0x0A, 0xFF }, "0AFF");
        Assert.Null(codec.Encode("0A", out _));
        Assert.Null(codec.Encode("zz", out _));
    }
}
