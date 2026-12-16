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

using DSC.TLink.ITv2;
using DSC.TLink.ITv2.Enumerations;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Issue #57: when a wrong encryption key leaves a session unable to decrypt, the panel restarts
/// the handshake by sending a fresh, unencrypted OpenSession on the same socket. NeoHub must
/// recognize that in the raw bytes (so it can close and let the panel reconnect) and must not
/// mistake ordinary ciphertext or corruption for it. The framing CRC is the guard.
/// </summary>
public class PlaintextOpenSessionDetectionTests
{
    private static byte[] Frame(string hex) =>
        hex.Split('-').Select(b => Convert.ToByte(b, 16)).ToArray();

    [Theory]
    // Real OpenSession frames (length byte through CRC), as the transport yields them.
    [InlineData("15-00-00-06-0A-3F-02-03-29-05-41-02-23-02-00-02-00-00-01-02-58-5A")] // 5.41 (Brian's panel)
    [InlineData("19-00-00-06-0A-DC-02-03-2B-05-63-02-23-02-00-02-00-00-02-01-03-03-02-01-E3-5C")] // 5.63 (#48)
    public void Recognizes_a_real_plaintext_OpenSession(string hex)
    {
        Assert.True(ITv2Session.IsPlaintextOpenSession(Frame(hex)));
    }

    [Fact]
    public void Rejects_an_OpenSession_frame_with_a_broken_crc()
    {
        var frame = Frame("19-00-00-06-0A-DC-02-03-2B-05-63-02-23-02-00-02-00-00-02-01-03-03-02-01-E3-5C");
        frame[^1] ^= 0xFF; // corrupt the CRC

        Assert.False(ITv2Session.IsPlaintextOpenSession(frame));
    }

    [Fact]
    public void Rejects_a_crc_valid_frame_that_is_not_an_OpenSession()
    {
        // A well-formed frame carrying a different command must not be mistaken for a restart.
        var data = new List<byte>
        {
            0x00, 0x00, // sender, receiver sequence
            (byte)((ushort)ITv2Command.Notification_Time_Date_Broadcast >> 8),
            (byte)((ushort)ITv2Command.Notification_Time_Date_Broadcast & 0xFF),
        };
        ITv2Framing.AddFraming(data);

        Assert.False(ITv2Session.IsPlaintextOpenSession(data.ToArray()));
    }

    [Theory]
    [InlineData(new byte[] { })] // empty
    [InlineData(new byte[] { 0x10, 0x20, 0x30 })] // too short / junk
    // A 16-byte AES block of ciphertext-like bytes: no valid framing, must be rejected.
    [InlineData(new byte[] { 0xC4, 0x3F, 0xE5, 0xCF, 0xB9, 0xFB, 0x13, 0x7F, 0xCF, 0x2F, 0x7E, 0xF3, 0x07, 0xFF, 0x76, 0x7F })]
    public void Rejects_ciphertext_and_garbage(byte[] bytes)
    {
        Assert.False(ITv2Session.IsPlaintextOpenSession(bytes));
    }
}
