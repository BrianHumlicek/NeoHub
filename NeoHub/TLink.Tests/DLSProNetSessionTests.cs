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
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Net;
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

    // Key that HeaderPayload's fake KeyID (00 03 11 22 33 44) derives to; matches DLSProNetReadWriteTests.
    private static readonly byte[] ExpectedKey =
    {
        0x20, 0x60, 0x04, 0x84, 0xE6, 0x80, 0x08, 0x39, 0x24, 0x42, 0x5C, 0x00, 0xD8, 0xB6, 0x31, 0xA2,
    };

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

    // Synthetic panel address used for the connect-through-GS step (TEST-NET-1, RFC 5737).
    private static readonly IPAddress PanelAddress = IPAddress.Parse("192.0.2.1");
    private const ushort ConsolePassword = 0xCAFE;

    [Fact]
    public async Task BringOnline_runs_console_handshake_then_parses_relayed_header()
    {
        // The panel answers each console step in turn: access-code OK, connect-through-GS OK,
        // then a relay reply (0x0003) carrying its device header. Reuse HeaderPayload as that header.
        var inbound = CleartextHeaderWire()
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.AccessCodeResponseCommand, new byte[] { 0x00 }))
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.ConnectThroughGsResponseCommand, new byte[] { 0x00 }))
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.RelayResponseCommand, HeaderPayload))
            .ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(
            pipe, NullLoggerFactory.Instance, ConsolePassword, PanelAddress, cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        Assert.False(session.IsOnline);

        var online = await session.BringOnlineAsync(cts.Token);

        Assert.True(online.IsSuccess, online.IsFailure ? online.Error!.Value.ToString() : null);
        Assert.True(session.IsOnline);
        Assert.NotNull(session.OnlineHeader);
        Assert.Equal(0x0329, session.OnlineHeader!.DeviceType);

        // The three outbound console frames, in order.
        var sent = await DecodeOutboundConsoleFramesAsync(pipe, expectedFrames: 3);

        // Step 1: console access-code (0x5001), body = console password nibble-expanded.
        Assert.Equal(DlsConsoleFrame.AccessCodeCommand, sent[0].Command);
        Assert.Equal(new byte[] { 0x0C, 0x0A, 0x0F, 0x0E }, sent[0].Body);

        // Step 2: connect-through-GS (0xE000), body = panel IPv4 bytes.
        Assert.Equal(DlsConsoleFrame.ConnectThroughGsCommand, sent[1].Command);
        Assert.Equal(PanelAddress.GetAddressBytes(), sent[1].Body);

        // Step 3: relay (0x0007) wrapping RequestToTransmitHeader (0x21), no data, sequence 0.
        Assert.Equal(DlsConsoleFrame.RelayCommand, sent[2].Command);
        var instruction = DLSProNetInstruction.Decode(sent[2].Body);
        Assert.True(instruction.IsSuccess, instruction.IsFailure ? instruction.Error!.Value.ToString() : null);
        Assert.Equal((ushort)DLSProNetCommand.RequestToTransmitHeader, instruction.Value.Instruction.Command);
        Assert.Empty(instruction.Value.Instruction.Data.ToArray());
        Assert.Equal(0x0000, instruction.Value.Sequence);
    }

    [Fact]
    public async Task BringOnline_falls_back_to_short_legacy_framing_when_networked_is_nacked()
    {
        // A Short-Legacy communicator NACKs the networked RequestToTransmitHeader with a relayed
        // 04-51-01-11-16 (command 0x51, error 0x01 "CRC incorrect"), exactly as the real panel did.
        // The session must then retry in short-legacy framing (05-21-00-00-1F-9B) and parse the header.
        var nackBody = new byte[] { 0x04, 0x51, 0x01, 0x11, 0x16 };
        var inbound = CleartextHeaderWire()
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.AccessCodeResponseCommand, new byte[] { 0x00 }))
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.ConnectThroughGsResponseCommand, new byte[] { 0x00 }))
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.RelayResponseCommand, nackBody))
            .Concat(EncryptedConsoleReplyWire(DlsConsoleFrame.RelayResponseCommand, HeaderPayload))
            .ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(
            pipe, NullLoggerFactory.Instance, ConsolePassword, PanelAddress, cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var online = await session.BringOnlineAsync(cts.Token);

        Assert.True(online.IsSuccess, online.IsFailure ? online.Error!.Value.ToString() : null);
        Assert.True(session.IsOnline);
        Assert.Equal(0x0329, session.OnlineHeader!.DeviceType);

        // Four outbound console frames: access, connect, networked 0x21 (NACKed), then legacy 0x21.
        var sent = await DecodeOutboundConsoleFramesAsync(pipe, expectedFrames: 4);

        // The third frame is the networked RequestToTransmitHeader that the panel rejected.
        Assert.Equal(DlsConsoleFrame.RelayCommand, sent[2].Command);
        var networked = DLSProNetInstruction.Decode(sent[2].Body);
        Assert.True(networked.IsSuccess, networked.IsFailure ? networked.Error!.Value.ToString() : null);
        Assert.Equal((ushort)DLSProNetCommand.RequestToTransmitHeader, networked.Value.Instruction.Command);

        // The fourth frame is the short-legacy header request, byte-for-byte 05-21-00-00-1F-9B.
        Assert.Equal(DlsConsoleFrame.RelayCommand, sent[3].Command);
        Assert.Equal(new byte[] { 0x05, 0x21, 0x00, 0x00, 0x1F, 0x9B }, sent[3].Body);
    }

    // An encrypted frame carrying a console reply with the given command and body.
    private static byte[] EncryptedConsoleReplyWire(ushort command, byte[] body)
    {
        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        var console = DlsConsoleFrame.Build(command, body);
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, console);
        return framing.WriteFrame(frame).Value;
    }

    // Drain all outbound bytes once, then decrypt + deframe each length-prefixed frame and parse
    // its console frame. (The outbound pipe is never completed, so it must be read exactly once.)
    private static async Task<(ushort Command, byte[] Body)[]> DecodeOutboundConsoleFramesAsync(
        TestDuplexPipe pipe, int expectedFrames)
    {
        var outbound = await pipe.ReadOutboundAsync();

        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);

        var result = new List<(ushort, byte[])>();
        var buffer = new ReadOnlySequence<byte>(outbound);
        while (framing.TryReadFrame(ref buffer, out var frame))
        {
            Assert.True(frame.IsSuccess, frame.IsFailure ? frame.Error!.Value.ToString() : null);

            var message = TLinkFrameCodec.Decode(frame.Value);
            Assert.True(message.IsSuccess, message.IsFailure ? message.Error!.Value.ToString() : null);

            var console = DlsConsoleFrame.Parse(message.Value.Payload.Span);
            Assert.True(console.IsSuccess, console.IsFailure ? console.Error!.Value.ToString() : null);
            result.Add((console.Value.Command, console.Value.Body));
        }

        Assert.Equal(expectedFrames, result.Count);
        return result.ToArray();
    }
}
