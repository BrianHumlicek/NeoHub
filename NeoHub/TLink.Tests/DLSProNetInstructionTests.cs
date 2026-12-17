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
using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Known-answer tests for the DLSProNet instruction envelope
/// ([length][command][data][checksum], big-endian, length = total - 2,
/// checksum = unsigned sum of all preceding bytes). The vectors are computed by
/// hand from the protocol rules and use only protocol command constants with
/// made-up data — no panel data.
/// </summary>
public class DLSProNetInstructionTests
{
    [Fact]
    public void Encodes_nop_to_known_bytes()
    {
        // NOP = 0xE006, no data. length = 4 (command + checksum).
        // checksum = 0x00+0x04+0xE0+0x06 = 0x00EA.
        var encoded = new DLSProNetInstruction(DLSProNetCommand.NOP, ReadOnlyMemory<byte>.Empty).Encode();

        Assert.Equal(new byte[] { 0x00, 0x04, 0xE0, 0x06, 0x00, 0xEA }, encoded);
    }

    [Fact]
    public void Encodes_command_with_data_to_known_bytes()
    {
        // command 0x0007, data 12 34 56. length = 7 (command + 3 data + checksum).
        // checksum = 0x00+0x07+0x00+0x07+0x12+0x34+0x56 = 0x00AA.
        var encoded = new DLSProNetInstruction(0x0007, new byte[] { 0x12, 0x34, 0x56 }).Encode();

        Assert.Equal(new byte[] { 0x00, 0x07, 0x00, 0x07, 0x12, 0x34, 0x56, 0x00, 0xAA }, encoded);
    }

    [Fact]
    public void Round_trips_command_and_data()
    {
        var data = new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 };
        var encoded = new DLSProNetInstruction(0x1234, data).Encode();

        var decoded = DLSProNetInstruction.Decode(encoded);

        Assert.True(decoded.IsSuccess, decoded.IsFailure ? decoded.Error!.Value.ToString() : null);
        Assert.Equal(0x1234, decoded.Value.Command);
        Assert.Equal(data, decoded.Value.Data.ToArray());
    }

    [Fact]
    public void Decode_rejects_bad_checksum()
    {
        var encoded = new DLSProNetInstruction(0x0007, new byte[] { 0x12, 0x34, 0x56 }).Encode();
        encoded[^1] ^= 0xFF; // corrupt the checksum low byte

        var decoded = DLSProNetInstruction.Decode(encoded);

        Assert.True(decoded.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, decoded.Error!.Value.Code);
    }

    [Fact]
    public void Decode_rejects_length_mismatch()
    {
        var encoded = new DLSProNetInstruction(0x0007, new byte[] { 0x12, 0x34, 0x56 }).Encode();
        encoded[1] ^= 0x01; // corrupt the declared length

        var decoded = DLSProNetInstruction.Decode(encoded);

        Assert.True(decoded.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, decoded.Error!.Value.Code);
    }

    [Fact]
    public void Decode_rejects_undersized_buffer()
    {
        var decoded = DLSProNetInstruction.Decode(new byte[] { 0x00, 0x04, 0xE0 });

        Assert.True(decoded.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, decoded.Error!.Value.Code);
    }
}
