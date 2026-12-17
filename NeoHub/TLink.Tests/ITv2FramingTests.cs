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
using System.Linq;
using DSC.TLink.ITv2;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Characterization tests for the ITv2 message envelope (<c>ITv2Framing</c>): the length prefix
/// (1-byte, or 2-byte with the 0x80 high-bit flag for long messages) and the trailing CRC-CCITT.
/// This is the ITv2-specific L3 envelope — distinct from the shared TLink frame — and these pin
/// its round-trip and corruption-rejection behaviour.
/// </summary>
public class ITv2FramingTests
{
    private static byte[] Frame(byte[] payload)
    {
        var list = new List<byte>(payload);
        ITv2Framing.AddFraming(list);
        return list.ToArray();
    }

    private static byte[] Unframe(byte[] framed)
    {
        ReadOnlySpan<byte> span = framed;
        ITv2Framing.RemoveFraming(ref span);
        return span.ToArray();
    }

    [Fact]
    public void Roundtrips_short_message_single_byte_length()
    {
        var payload = new byte[] { 0x01, 0x02, 0x03, 0x04 };

        Assert.Equal(payload, Unframe(Frame(payload)));
    }

    [Fact]
    public void Roundtrips_long_message_two_byte_length()
    {
        // 130-byte payload → framed length 132 (> 0x7F), forcing the 2-byte length form.
        var payload = Enumerable.Range(0, 130).Select(i => (byte)i).ToArray();

        var framed = Frame(payload);

        Assert.True((framed[0] & 0x80) != 0, "expected the 2-byte length form for a long message");
        Assert.Equal(payload, Unframe(framed));
    }

    [Fact]
    public void Rejects_corrupted_payload_via_crc()
    {
        var framed = Frame(new byte[] { 0x10, 0x20, 0x30, 0x40 });
        framed[2] ^= 0xFF; // flip a payload byte (index 0 is the length byte)

        var threw = false;
        ReadOnlySpan<byte> span = framed;
        try
        {
            ITv2Framing.RemoveFraming(ref span);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        Assert.True(threw, "expected a CRC framing error");
    }
}
