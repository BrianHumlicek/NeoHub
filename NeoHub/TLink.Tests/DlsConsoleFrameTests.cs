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

/// <summary>
/// Known-answer tests for the TLink console-session frame
/// (<c>[length][command][flag=0xFF][body][checksum]</c>, checksum = 16-bit additive sum).
///
/// The access-code vector uses the DLS <b>default</b> console password 0xCAFE (a published
/// default, not a secret) because its nibble form exercises the expansion. The connect vector
/// uses a synthetic documentation IP (RFC 5737). No real panel configuration is embedded.
/// </summary>
public class DlsConsoleFrameTests
{
    [Fact]
    public void NibbleExpand_splits_each_byte_high_then_low()
    {
        Assert.Equal(new byte[] { 0x0C, 0x0A, 0x0F, 0x0E }, DlsConsoleFrame.NibbleExpand(0xCAFE));
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00 }, DlsConsoleFrame.NibbleExpand(0x0000));
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x04 }, DlsConsoleFrame.NibbleExpand(0x1234));
    }

    [Fact]
    public void Build_access_code_frame_is_byte_exact()
    {
        // command 0x5001, flag 0xFF, body = NibbleExpand(0xCAFE); checksum = sum of all prior bytes.
        var frame = DlsConsoleFrame.Build(DlsConsoleFrame.AccessCodeCommand, DlsConsoleFrame.NibbleExpand(0xCAFE));
        Assert.Equal(
            new byte[] { 0x00, 0x09, 0x50, 0x01, 0xFF, 0x0C, 0x0A, 0x0F, 0x0E, 0x01, 0x8C },
            frame);
    }

    [Fact]
    public void Build_connect_through_gs_frame_is_byte_exact()
    {
        // command 0xE000, body = IPv4 bytes 192.0.2.1 (synthetic); checksum = additive sum.
        var frame = DlsConsoleFrame.Build(DlsConsoleFrame.ConnectThroughGsCommand, new byte[] { 0xC0, 0x00, 0x02, 0x01 });
        // len = 9; sum(00 09 E0 00 FF C0 00 02 01) = 0x02AB.
        Assert.Equal(
            new byte[] { 0x00, 0x09, 0xE0, 0x00, 0xFF, 0xC0, 0x00, 0x02, 0x01, 0x02, 0xAB },
            frame);
    }

    [Fact]
    public void Build_relay_wraps_instruction_and_sums_correctly()
    {
        // A faithful RequestToTransmitHeader instruction: seq 0, panel 1, command 0x21, no data.
        var instruction = new byte[] { 0x00, 0x07, 0x00, 0x00, 0x01, 0x00, 0x21, 0xCB, 0x34 };
        var frame = DlsConsoleFrame.BuildRelay(instruction);
        // len = 9 + 5 = 0x0E; command 0x0007; flag 0xFF; sum over 00 0E 00 07 FF <instr> = 0x023C.
        Assert.Equal(
            new byte[] { 0x00, 0x0E, 0x00, 0x07, 0xFF, 0x00, 0x07, 0x00, 0x00, 0x01, 0x00, 0x21, 0xCB, 0x34, 0x02, 0x3C },
            frame);
    }

    [Fact]
    public void Parse_round_trips_build()
    {
        var body = new byte[] { 0x11, 0x22, 0x33 };
        var frame = DlsConsoleFrame.Build(0xE000, body, flag: 0xFF);

        var parsed = DlsConsoleFrame.Parse(frame);

        Assert.True(parsed.IsSuccess, parsed.IsFailure ? parsed.Error!.Value.ToString() : null);
        Assert.Equal(0xE000, parsed.Value.Command);
        Assert.Equal(0xFF, parsed.Value.Flag);
        Assert.Equal(body, parsed.Value.Body);
    }

    [Fact]
    public void Parse_rejects_bad_checksum()
    {
        var frame = DlsConsoleFrame.Build(0x5001, new byte[] { 0x0C, 0x0A, 0x0F, 0x0E });
        frame[^1] ^= 0xFF; // corrupt the checksum

        var parsed = DlsConsoleFrame.Parse(frame);

        Assert.True(parsed.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, parsed.Error!.Value.Code);
    }

    [Fact]
    public void Parse_rejects_length_mismatch()
    {
        var frame = DlsConsoleFrame.Build(0x5001, new byte[] { 0x0C, 0x0A, 0x0F, 0x0E });
        frame[1] += 1; // declared length no longer matches the actual size

        var parsed = DlsConsoleFrame.Parse(frame);

        Assert.True(parsed.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, parsed.Error!.Value.Code);
    }

    [Fact]
    public void Parse_rejects_too_short()
    {
        var parsed = DlsConsoleFrame.Parse(new byte[] { 0x00, 0x01, 0x02 });

        Assert.True(parsed.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, parsed.Error!.Value.Code);
    }
}
