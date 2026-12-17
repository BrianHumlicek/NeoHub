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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DSC.TLink.DLSProNet;
using DSC.TLink.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Known-answer regression gate for the DLSProNet transport + session-key derivation.
///
/// The vectors are SYNTHETIC: a device header with an obviously fake serial
/// (KeyID 00 03 11 22 33 44) and made-up instruction payloads, produced with faithful ports of
/// the real algorithms (0xD003 header CRC, 0xA001 key CRC + table scramble, AES-ECB zero-pad).
/// No real panel, capture, binary, or configuration data is embedded. The header CRC is valid,
/// so the production parser accepts it; the derivation was cross-checked against the shipping
/// C# code, which this test re-verifies.
/// </summary>
public class DLSProNetReplayTests
{
    private static readonly byte[] HeaderPayload =
    {
        0x00, 0x30, 0xE0, 0x05, 0x05, 0x05, 0x05, 0x00, 0x27, 0x03, 0x29, 0x54, 0x01, 0x00, 0x01, 0x0A,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x03, 0x00, 0x00, 0x10, 0x03, 0x03,
        0x01, 0x03, 0x00, 0x00, 0x02, 0x04, 0x01, 0x06, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x81, 0xAE,
        0x05, 0xB4,
    };

    private static readonly byte[] ExpectedKeyId = { 0x00, 0x03, 0x11, 0x22, 0x33, 0x44 };

    private static readonly byte[] ExpectedKey =
    {
        0x20, 0x60, 0x04, 0x84, 0xE6, 0x80, 0x08, 0x39, 0x24, 0x42, 0x5C, 0x00, 0xD8, 0xB6, 0x31, 0xA2,
    };

    private static readonly (byte[] Wire, byte[] ExpectedPayload)[] Frames =
    {
        // frame 1
        (
            new byte[]
            {
                0x00, 0x10, 0x41, 0x50, 0x59, 0xE9, 0x41, 0xE0, 0x92, 0x59, 0x23, 0xDC, 0x4C, 0xB5, 0x37, 0xC4,
                0x03, 0x9D,
            },
            new byte[]
            {
                0x00, 0x06, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6,
            }
        ),
        // frame 2
        (
            new byte[]
            {
                0x00, 0x20, 0x28, 0x63, 0x83, 0xBB, 0x09, 0xA0, 0x63, 0x46, 0x47, 0x44, 0x15, 0x11, 0xB3, 0x64,
                0x55, 0xC7, 0x42, 0xE2, 0x8C, 0x70, 0xA4, 0x3C, 0x29, 0xAD, 0xA2, 0x66, 0x35, 0x41, 0x18, 0x38,
                0x0C, 0xB2,
            },
            new byte[]
            {
                0x00, 0x0A, 0x7E, 0x7F, 0x7D, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5,
            }
        ),
        // frame 3
        (
            new byte[]
            {
                0x00, 0x30, 0xC8, 0x32, 0x4F, 0x80, 0x07, 0x22, 0xA7, 0xBE, 0xCF, 0xB5, 0x2E, 0xA3, 0x77, 0x8C,
                0x10, 0x98, 0x96, 0xEE, 0xC9, 0xD8, 0xEC, 0x32, 0xD8, 0xF5, 0xC9, 0xED, 0x5C, 0xF3, 0xD2, 0xF3,
                0xBB, 0xD9, 0x02, 0xB2, 0xA1, 0x7B, 0xF7, 0x2A, 0x50, 0x1A, 0x92, 0xDA, 0xF1, 0xCB, 0x66, 0x66,
                0x43, 0x04,
            },
            new byte[]
            {
                0x00, 0x24, 0xC0, 0xC1, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xCB, 0xCC, 0xCD,
                0xCE, 0xCF, 0xC0, 0xC1, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xCB, 0xCC, 0xCD,
                0xCE, 0xCF, 0xC0, 0xC1,
            }
        ),
    };

    [Fact]
    public void Device_header_parses_to_expected_keyid_and_encryption_flag()
    {
        var header = DLSProNetHeader.ParseInitialHeader(HeaderPayload.ToList());

        Assert.Equal(ExpectedKeyId, header.KeyID);
        Assert.True(header.Encrypted);
    }

    [Fact]
    public void Session_key_derives_byte_for_byte_from_the_header()
    {
        var header = DLSProNetHeader.ParseInitialHeader(HeaderPayload.ToList());

        Assert.Equal(ExpectedKey, AESKeyGenerator.FromDeviceHeader(header));
    }

    [Fact]
    public async Task Transport_decrypts_and_deframes_encrypted_frames()
    {
        foreach (var (wire, expectedPayload) in Frames)
        {
            var pipe = TestDuplexPipe.WithInbound(wire);
            var transport = new DLSTLinkTransport(pipe, NullLogger<DLSTLinkTransport>.Instance);
            transport.ActivateEncryption(ExpectedKey);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = await transport.ReadMessageAsync(cts.Token);

            Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
            Assert.Equal(expectedPayload, result.Value.Payload.ToArray());
        }
    }
}
