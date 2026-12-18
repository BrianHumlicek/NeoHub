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

using System;
using System.Collections.Generic;
using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Known-answer and round-trip tests for the DLSProNet section-number-ID range grammar
/// ([flags][module?][section hi,lo x N][index-1?][count?], big-endian). Vectors are
/// computed by hand from the protocol rules and use synthetic section numbers only -
/// no panel data.
/// </summary>
public class SectionNumberIdTests
{
    [Fact]
    public void SingleSection_NoOptionalFields_EncodesFlagsZero()
    {
        var range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } };
        // flags 0x00, section 0x1320 big-endian
        Assert.Equal(new byte[] { 0x00, 0x13, 0x20 }, range.GetByteValue());
    }

    [Fact]
    public void ModuleNumber_SetsFlagAndPrecedesSectionNumbers()
    {
        var range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, ModuleNumber = 0x02 };
        // flags 0x04 (ModuleNumberIsUsed), then module 0x02, then section 0x0100
        Assert.Equal(new byte[] { 0x04, 0x02, 0x01, 0x00 }, range.GetByteValue());
    }

    [Fact]
    public void Index_IsStoredAsIndexMinusOne_AndFollowsSectionNumbers()
    {
        var range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0059 }, Index = 3 };
        // flags 0x01 (IndexIsUsed), section 0x0059, then (Index - 1) = 0x02
        Assert.Equal(new byte[] { 0x01, 0x00, 0x59, 0x02 }, range.GetByteValue());
    }

    [Fact]
    public void SectionNumberCount_SetsFlagAndTrailingCountByte()
    {
        var range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, SectionNumberCount = 5 };
        // flags 0x02 (CountIsUsed), section 0x0100, then count 0x05
        Assert.Equal(new byte[] { 0x02, 0x01, 0x00, 0x05 }, range.GetByteValue());
    }

    [Fact]
    public void MultipleSubSections_EncodeCountMinusOneInHighNibble()
    {
        var range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0007, 0x07E0 } };
        // flags 0x10 (SubSectionCount = (2-1) << 4), then both section numbers big-endian
        Assert.Equal(new byte[] { 0x10, 0x00, 0x07, 0x07, 0xE0 }, range.GetByteValue());
    }

    [Fact]
    public void Virtual_SetsHighFlagBitWithoutExtraByte()
    {
        var range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, Virtual = true };
        Assert.Equal(new byte[] { 0x08, 0x01, 0x00 }, range.GetByteValue());
    }

    [Fact]
    public void AllOptionalFields_EmitInCanonicalOrder()
    {
        var range = new SectionNumberIdRange
        {
            SectionNumbers = new ushort[] { 0x0007, 0x07E0 },
            ModuleNumber = 0x02,
            Index = 4,
            SectionNumberCount = 3,
            Virtual = true,
        };
        // flags = Module|Index|Count|Virtual|SubSection(1): 0x04|0x01|0x02|0x08|0x10 = 0x1F
        // [flags][module][sec0 hi,lo][sec1 hi,lo][index-1][count]
        Assert.Equal(new byte[] { 0x1F, 0x02, 0x00, 0x07, 0x07, 0xE0, 0x03, 0x03 }, range.GetByteValue());
    }

    [Theory]
    [InlineData(0x00, 3)] // flags only + one section
    [InlineData(0x04, 4)] // + module
    [InlineData(0x01, 4)] // + index
    [InlineData(0x02, 4)] // + count
    [InlineData(0x10, 5)] // one extra sub-section
    [InlineData(0x70, 17)] // seven extra sub-sections (max) => 3 + 7*2 + 1 section already in base
    [InlineData(0x1F, 8)] // module + index + count + virtual + one extra sub-section
    [InlineData(0x80, 3)] // MaskIsUsed does not change descriptor size
    public void ByteArraySizeFromFlags_MatchesSpec(int flags, int expectedSize)
    {
        Assert.Equal(expectedSize, SectionNumberIdRange.ByteArraySizeFromFlags((byte)flags));
    }

    public static IEnumerable<object[]> RoundTripCases()
    {
        yield return new object[] { new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } } };
        yield return new object[] { new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, ModuleNumber = 2 } };
        yield return new object[] { new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0059 }, Index = 7 } };
        yield return new object[] { new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, SectionNumberCount = 9 } };
        yield return new object[] { new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0007, 0x07E0, 0x0010 }, Virtual = true } };
        yield return new object[] { new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0007, 0x07E0 }, ModuleNumber = 2, Index = 4, SectionNumberCount = 3, Virtual = true } };
    }

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void Range_RoundTrips(SectionNumberIdRange original)
    {
        byte[] wire = original.GetByteValue();
        Assert.Equal(wire.Length, original.ByteArraySize);

        var parsed = SectionNumberIdRange.FromByteValue(wire);
        Assert.Equal(original.SectionNumbers, parsed.SectionNumbers);
        Assert.Equal(original.ModuleNumber, parsed.ModuleNumber);
        Assert.Equal(original.Index, parsed.Index);
        Assert.Equal(original.SectionNumberCount, parsed.SectionNumberCount);
        Assert.Equal(original.Virtual, parsed.Virtual);
        Assert.Equal(wire, parsed.GetByteValue());
    }

    [Fact]
    public void Collection_ConcatenatesRanges_AndRoundTrips()
    {
        var collection = new SectionNumberIdRangeCollection(new[]
        {
            new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } },
            new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, ModuleNumber = 2, Index = 3 },
        });

        // 0x00 13 20  |  0x05 02 01 00 02   (flags Module|Index = 0x05)
        var expected = new byte[] { 0x00, 0x13, 0x20, 0x05, 0x02, 0x01, 0x00, 0x02 };
        Assert.Equal(expected, collection.GetByteValue());
        Assert.Equal(expected.Length, collection.ByteArraySize);

        var parsed = SectionNumberIdRangeCollection.FromByteValue(expected);
        Assert.Equal(2, parsed.Ranges.Count);
        Assert.Equal(expected, parsed.GetByteValue());
    }

    [Fact]
    public void Collection_WrapsAsInstructionData_WithCatalogCommandCodes()
    {
        // The read request is the collection bytes carried as instruction data under the
        // device-catalog upload command. Here 0x0007 stands in for a catalog command code.
        var collection = new SectionNumberIdRangeCollection(new[]
        {
            new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } },
        });
        byte[] frame = new DLSProNetInstruction(0x0007, collection.GetByteValue()).Encode(0x0000, 0x01);

        var decoded = DLSProNetInstruction.Decode(frame);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(0x0007, decoded.Value.Instruction.Command);
        Assert.Equal(collection.GetByteValue(), decoded.Value.Instruction.Data.ToArray());
    }

    [Fact]
    public void FromByteValue_Throws_WhenTrailingBytesDoNotFormARange()
    {
        // 0x00 => a 3-byte range, but only 2 bytes follow for the second range.
        var bytes = new byte[] { 0x00, 0x13, 0x20, 0x00, 0x01 };
        Assert.Throws<ArgumentException>(() => SectionNumberIdRangeCollection.FromByteValue(bytes));
    }
}
