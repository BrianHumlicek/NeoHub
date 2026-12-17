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
/// Drives <see cref="DLSProNetSession"/> end to end over an in-memory pipe using
/// the same SYNTHETIC vectors as <see cref="DLSProNetReplayTests"/> (fake KeyID
/// 00 03 11 22 33 44, made-up payloads). Verifies the session reads the cleartext
/// device header, derives + activates the key through the production parser and
/// keygen, and then decrypts a reply frame. No real panel data is embedded.
/// </summary>
public class DLSProNetSessionTests
{
    private static readonly byte[] HeaderPayload =
    {
        0x00, 0x30, 0xE0, 0x05, 0x05, 0x05, 0x05, 0x00, 0x27, 0x03, 0x29, 0x54, 0x01, 0x00, 0x01, 0x0A,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x03, 0x00, 0x00, 0x10, 0x03, 0x03,
        0x01, 0x03, 0x00, 0x00, 0x02, 0x04, 0x01, 0x06, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x81, 0xAE,
        0x05, 0xB4,
    };

    private static readonly byte[] ExpectedKeyId = { 0x00, 0x03, 0x11, 0x22, 0x33, 0x44 };

    // One encrypted reply frame + its expected plaintext payload (from the replay vectors).
    private static readonly byte[] ReplyWire =
    {
        0x00, 0x10, 0x41, 0x50, 0x59, 0xE9, 0x41, 0xE0, 0x92, 0x59, 0x23, 0xDC, 0x4C, 0xB5, 0x37, 0xC4,
        0x03, 0x9D,
    };

    private static readonly byte[] ReplyPayload = { 0x00, 0x06, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6 };

    private static readonly byte[] InboundConsoleHeader = { 0x01, 0x00, 0x00 };

    private static byte[] CleartextHeaderWire()
    {
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, HeaderPayload);
        var wire = new byte[2 + frame.Length];
        wire[0] = (byte)(frame.Length >> 8);
        wire[1] = (byte)(frame.Length & 0xFF);
        frame.CopyTo(wire, 2);
        return wire;
    }

    [Fact]
    public async Task Connects_parses_header_and_activates_encryption()
    {
        var pipe = TestDuplexPipe.WithInbound(CleartextHeaderWire());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
        await using var session = result.Value;

        Assert.Equal(ExpectedKeyId, session.DeviceHeader.KeyID);
        Assert.True(session.DeviceHeader.Encrypted);
        Assert.True(session.EncryptionActive);
    }

    [Fact]
    public async Task Exchange_returns_the_decrypted_reply()
    {
        var inbound = CleartextHeaderWire().Concat(ReplyWire).ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var command = new byte[] { 0x00, 0x04, 0x00, 0x00 };
        var exchange = await session.ExchangeAsync(command, cts.Token);

        Assert.True(exchange.IsSuccess, exchange.IsFailure ? exchange.Error!.Value.ToString() : null);
        Assert.Equal(ReplyPayload, exchange.Value.ToArray());
    }
}
