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
/// ([length][sequence][panel][command][data][crc], big-endian, length = total - 2, crc = the
/// 0xD003 DLSProNet CRC over all preceding bytes). The CRC vectors were computed independently
/// (a reference implementation in Python) and cross-checked against captured DLS traffic, not
/// derived from the code under test; the data is made-up and uses only protocol command
/// constants — no panel data. Panel number 1 matches a single networked (IP) connection.
/// </summary>
public class DLSProNetInstructionTests
{
    [Fact]
    public void Encodes_nop_to_known_bytes()
    {
        // NOP = 0xE006, no data, sequence 0, panel 1. length = 7 (sequence + panel + command + crc).
        // CRC(00 07 00 00 01 E0 06) = 0x96A1.
        var encoded = new DLSProNetInstruction(DLSProNetCommand.NOP, ReadOnlyMemory<byte>.Empty).Encode(0x0000, 0x01);

        Assert.Equal(new byte[] { 0x00, 0x07, 0x00, 0x00, 0x01, 0xE0, 0x06, 0x96, 0xA1 }, encoded);
    }

    [Fact]
    public void Encodes_command_with_data_to_known_bytes()
    {
        // command 0x0007, sequence 0, panel 1, data 12 34 56. length = 10 (sequence + panel + command + 3 data + crc).
        // CRC(00 0A 00 00 01 00 07 12 34 56) = 0x0040.
        var encoded = new DLSProNetInstruction(0x0007, new byte[] { 0x12, 0x34, 0x56 }).Encode(0x0000, 0x01);

        Assert.Equal(new byte[] { 0x00, 0x0A, 0x00, 0x00, 0x01, 0x00, 0x07, 0x12, 0x34, 0x56, 0x00, 0x40 }, encoded);
    }

    [Fact]
    public void Round_trips_sequence_panel_command_and_data()
    {
        var data = new byte[] { 0xA1, 0xB2, 0xC3, 0xD4 };
        var encoded = new DLSProNetInstruction(0x1234, data).Encode(0x0042, 0x01);

        var decoded = DLSProNetInstruction.Decode(encoded);

        Assert.True(decoded.IsSuccess, decoded.IsFailure ? decoded.Error!.Value.ToString() : null);
        Assert.Equal(0x0042, decoded.Value.Sequence);
        Assert.Equal(0x01, decoded.Value.PanelNumber);
        Assert.Equal(0x1234, decoded.Value.Instruction.Command);
        Assert.Equal(data, decoded.Value.Instruction.Data.ToArray());
    }

    [Fact]
    public void Decode_rejects_bad_crc()
    {
        var encoded = new DLSProNetInstruction(0x0007, new byte[] { 0x12, 0x34, 0x56 }).Encode(0x0000, 0x01);
        encoded[^1] ^= 0xFF; // corrupt the CRC low byte

        var decoded = DLSProNetInstruction.Decode(encoded);

        Assert.True(decoded.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, decoded.Error!.Value.Code);
    }

    [Fact]
    public void Decode_rejects_length_mismatch()
    {
        var encoded = new DLSProNetInstruction(0x0007, new byte[] { 0x12, 0x34, 0x56 }).Encode(0x0000, 0x01);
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

    [Fact]
    public void EncodeShortLegacy_matches_the_captured_header_request()
    {
        // RequestToTransmitHeader (0x21) with the 00-00 argument, short-legacy framed, is the exact
        // frame the real panel answered: 05-21-00-00-1F-9B (length 5, command 0x21, CRC 0x1F9B).
        var encoded = new DLSProNetInstruction(DLSProNetCommand.RequestToTransmitHeader, new byte[] { 0x00, 0x00 })
            .EncodeShortLegacy();

        Assert.Equal(new byte[] { 0x05, 0x21, 0x00, 0x00, 0x1F, 0x9B }, encoded);
    }

    [Fact]
    public void DecodeShortLegacy_round_trips_command_and_data()
    {
        var encoded = new DLSProNetInstruction(0x0029, new byte[] { 0xAA, 0xBB }).EncodeShortLegacy();

        var decoded = DLSProNetInstruction.DecodeShortLegacy(encoded);

        Assert.True(decoded.IsSuccess, decoded.IsFailure ? decoded.Error!.Value.ToString() : null);
        Assert.Equal(0x0029, decoded.Value.Command);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, decoded.Value.Data.ToArray());
    }

    [Fact]
    public void DecodeShortLegacy_parses_the_panel_nack()
    {
        // The real panel's rejection of the networked header request: 04-51-01-11-16 — a short-legacy
        // NACK (command 0x51, error code 0x01), which DLSProNetNack must flag as a failure.
        var decoded = DLSProNetInstruction.DecodeShortLegacy(new byte[] { 0x04, 0x51, 0x01, 0x11, 0x16 });

        Assert.True(decoded.IsSuccess, decoded.IsFailure ? decoded.Error!.Value.ToString() : null);
        Assert.Equal((ushort)DLSProNetCommand.ErrorDataShortLegacy, decoded.Value.Command);
        Assert.Equal(new byte[] { 0x01 }, decoded.Value.Data.ToArray());

        var nack = DLSProNetNack.Check(decoded.Value);
        Assert.True(nack.IsFailure);
        Assert.Equal(TLinkErrorCode.Nack, nack.Error!.Value.Code);
    }

    [Fact]
    public void DecodeShortLegacy_rejects_bad_crc()
    {
        var encoded = new DLSProNetInstruction(0x0021, new byte[] { 0x00, 0x00 }).EncodeShortLegacy();
        encoded[^1] ^= 0xFF;

        var decoded = DLSProNetInstruction.DecodeShortLegacy(encoded);

        Assert.True(decoded.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, decoded.Error!.Value.Code);
    }

    [Fact]
    public void DecodeShortLegacy_rejects_length_mismatch()
    {
        var encoded = new DLSProNetInstruction(0x0021, new byte[] { 0x00, 0x00 }).EncodeShortLegacy();
        encoded[0] ^= 0x01; // corrupt the declared length

        var decoded = DLSProNetInstruction.DecodeShortLegacy(encoded);

        Assert.True(decoded.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, decoded.Error!.Value.Code);
    }
}
