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
/// Tests the typed DLSProNet command layer: NACK classification and the session's
/// SendCommandAsync / NopAsync. End-to-end cases drive the session over an
/// in-memory pipe, building the panel's encrypted replies from the key derived
/// from the synthetic device header (fake KeyID 00 03 11 22 33 44). No real panel data.
/// </summary>
public class DLSProNetTypedCommandTests
{
    private static readonly byte[] HeaderPayload =
    {
        0x00, 0x30, 0xE0, 0x05, 0x05, 0x05, 0x05, 0x00, 0x27, 0x03, 0x29, 0x54, 0x01, 0x00, 0x01, 0x0A,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x03, 0x00, 0x00, 0x10, 0x03, 0x03,
        0x01, 0x03, 0x00, 0x00, 0x02, 0x04, 0x01, 0x06, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x81, 0xAE,
        0x05, 0xB4,
    };

    private static readonly byte[] ExpectedKey =
    {
        0x20, 0x60, 0x04, 0x84, 0xE6, 0x80, 0x08, 0x39, 0x24, 0x42, 0x5C, 0x00, 0xD8, 0xB6, 0x31, 0xA2,
    };

    private static readonly byte[] InboundConsoleHeader = { 0x01, 0x00, 0x00 };

    // ---- NACK classification (pure) ----

    [Fact]
    public void Ack_and_data_responses_are_not_nacks()
    {
        Assert.True(DLSProNetNack.Check(new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty)).IsSuccess);
        Assert.True(DLSProNetNack.Check(new DLSProNetInstruction(DLSProNetCommand.DataResponse, new byte[] { 0x01 })).IsSuccess);
    }

    [Fact]
    public void Rejection_commands_classify_as_nacks()
    {
        Assert.True(DLSProNetNack.Check(new DLSProNetInstruction(DLSProNetCommand.BadChecksumOrLength, ReadOnlyMemory<byte>.Empty)).IsFailure);
        Assert.True(DLSProNetNack.Check(new DLSProNetInstruction(DLSProNetCommand.InvalidCommand, ReadOnlyMemory<byte>.Empty)).IsFailure);
    }

    [Fact]
    public void Error_data_response_maps_code_to_nack()
    {
        var result = DLSProNetNack.Check(new DLSProNetInstruction(DLSProNetCommand.ErrorData, new byte[] { 6 }));

        Assert.True(result.IsFailure);
        Assert.Equal(TLinkErrorCode.Nack, result.Error!.Value.Code);
    }

    [Fact]
    public void Error_data_response_without_code_is_a_nack()
    {
        Assert.True(DLSProNetNack.Check(new DLSProNetInstruction(DLSProNetCommand.ErrorData, ReadOnlyMemory<byte>.Empty)).IsFailure);
    }

    // ---- End-to-end over the session ----

    [Fact]
    public async Task Nop_returns_the_panel_ack()
    {
        var ack = new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty);
        var inbound = CleartextHeaderWire().Concat(EncryptedReplyWire(ack)).ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var reply = await session.NopAsync(ct: cts.Token);

        Assert.True(reply.IsSuccess, reply.IsFailure ? reply.Error!.Value.ToString() : null);
        Assert.Equal((ushort)DLSProNetCommand.ACK, reply.Value.Command);
    }

    [Fact]
    public async Task Nop_routes_direct_for_the_communicator_module()
    {
        // A communicator-module NOP must travel as a bare direct frame and expect a bare direct
        // reply. If it wrongly tunnelled, it would look for a 0x0003 relay reply and fail to parse
        // this direct one — so a success here proves the direct routing.
        var ack = new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty);
        var inbound = CleartextHeaderWire().Concat(EncryptedDirectReplyWire(ack)).ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var reply = await session.NopAsync(DlsOptionTransport.CommunicatorDirect, cts.Token);

        Assert.True(reply.IsSuccess, reply.IsFailure ? reply.Error!.Value.ToString() : null);
        Assert.Equal((ushort)DLSProNetCommand.ACK, reply.Value.Command);
    }

    [Fact]
    public async Task KeepAlive_sends_the_direct_nop_when_idle_and_stops_on_dispose()
    {
        // The peer goes silent after its header, so dispose must also cancel a NOP awaiting its reply.
        var pipe = TestDuplexPipe.WithOpenInbound(CleartextHeaderWire());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var session = (await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token)).Value;

        session.StartKeepAlive(TimeSpan.FromMilliseconds(20));
        var sent = await pipe.ReadOutboundAsync().WaitAsync(cts.Token);

        // Encrypted wire frame of the genuine DLS direct NOP payload.
        Assert.Equal(EncryptedClientWire(new byte[] { 0x00, 0x04, 0xE0, 0x06, 0x00, 0xEA }), sent);
        await session.DisposeAsync().AsTask().WaitAsync(cts.Token);
    }

    [Fact]
    public async Task KeepAlive_uses_the_short_legacy_nop_after_panel_traffic()
    {
        var accepted = new byte[] { 0x00 };
        var inbound = CleartextHeaderWire()
            .Concat(EncryptedConsoleWire(DlsConsoleFrame.AccessCodeResponseCommand, accepted))
            .Concat(EncryptedConsoleWire(DlsConsoleFrame.ConnectThroughGsResponseCommand, accepted))
            .Concat(EncryptedConsoleWire(DlsConsoleFrame.RelayResponseCommand, new byte[] { 0x04, 0x51, 0x01, 0x11, 0x16 }))
            .Concat(EncryptedConsoleWire(DlsConsoleFrame.RelayResponseCommand, new byte[]
            {
                0x05, 0x05, 0x05, 0x00, 0x1B, 0x01, 0x20, 0x13, 0x1F, 0x00, 0x01, 0x05, 0x20, 0x32, 0x00, 0x00,
                0x00, 0x03, 0x00, 0x00, 0x10, 0x03, 0x01, 0x02, 0x03, 0x00, 0x00, 0x02, 0x01, 0x01, 0x22, 0x15,
            }))
            .Concat(EncryptedConsoleWire(DlsConsoleFrame.RelayResponseCommand, new byte[] { 0x04, 0x50, 0x00, 0x73, 0x9A }))
            .ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var session = (await DLSProNetSession.CreateAsync(
            pipe, NullLoggerFactory.Instance, panelAddress: System.Net.IPAddress.Loopback, ct: cts.Token)).Value;
        var online = await session.BringOnlineAsync(cts.Token);
        Assert.True(online.IsSuccess, online.IsFailure ? online.Error!.Value.ToString() : null);
        Assert.True(session.UsesShortLegacyFraming);

        // Genuine DLS tunnelled NOP payload; the panel acknowledges it with 0x50.
        var expected = EncryptedClientWire(new byte[] { 0x00, 0x09, 0x00, 0x07, 0xFF, 0x03, 0x55, 0x4D, 0xD7, 0x02, 0x8B });

        await pipe.ReadOutboundAsync();
        var ping = await session.NopAsync(DlsOptionTransport.PanelTunnel, cts.Token);
        Assert.True(ping.IsSuccess, ping.IsFailure ? ping.Error!.Value.ToString() : null);
        Assert.Equal(expected, await pipe.ReadOutboundAsync());

        // The panel was addressed last, so the keepalive must take the same form.
        session.StartKeepAlive(TimeSpan.FromMilliseconds(20));
        Assert.Equal(expected, await pipe.ReadOutboundAsync().WaitAsync(cts.Token));
    }

    [Fact]
    public async Task PrimeAfterOnline_sends_a_direct_communicator_read()
    {
        // The post-online prime is a read-only direct 0xE009 communicator read. Feeding a bare direct
        // reply (0x0020 data response) and getting success proves it went out as a direct frame — had
        // it tunnelled, it would expect a 0x0003 relay reply and fail to parse this one.
        var dataResponse = new DLSProNetInstruction(0x0020, new byte[] { 0x01, 0x02, 0x03, 0x04 });
        var inbound = CleartextHeaderWire().Concat(EncryptedDirectReplyWire(dataResponse)).ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var result = await session.PrimeAfterOnlineAsync(cts.Token);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
    }

    [Fact]
    public async Task SendCommand_surfaces_error_response_as_failure()
    {
        var error = new DLSProNetInstruction(DLSProNetCommand.ErrorData, new byte[] { 6 });
        var inbound = CleartextHeaderWire().Concat(EncryptedReplyWire(error)).ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var reply = await session.NopAsync(ct: cts.Token);

        Assert.True(reply.IsFailure);
        Assert.Equal(TLinkErrorCode.Nack, reply.Error!.Value.Code);
    }

    [Fact]
    public async Task Sequence_number_advances_across_commands()
    {
        var ack = new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty);
        // Two replies: the first echoes sequence 0, the second echoes 1 — matching the session's
        // incrementing counter. If the session did not advance, the second exchange would mismatch.
        var inbound = CleartextHeaderWire()
            .Concat(EncryptedReplyWire(ack, 0x0000))
            .Concat(EncryptedReplyWire(ack, 0x0001))
            .ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var first = await session.NopAsync(ct: cts.Token);
        Assert.True(first.IsSuccess, first.IsFailure ? first.Error!.Value.ToString() : null);

        var second = await session.NopAsync(ct: cts.Token);
        Assert.True(second.IsSuccess, second.IsFailure ? second.Error!.Value.ToString() : null);
    }

    [Fact]
    public async Task Reply_with_wrong_sequence_is_rejected()
    {
        var ack = new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty);
        // The panel echoes the wrong sequence (7) for the session's first command (0).
        var inbound = CleartextHeaderWire().Concat(EncryptedReplyWire(ack, 0x0007)).ToArray();
        var pipe = TestDuplexPipe.WithInbound(inbound);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var createResult = await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token);
        Assert.True(createResult.IsSuccess, createResult.IsFailure ? createResult.Error!.Value.ToString() : null);
        await using var session = createResult.Value;

        var reply = await session.NopAsync(ct: cts.Token);

        Assert.True(reply.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, reply.Error!.Value.Code);
    }

    // ---- helpers ----

    private static byte[] CleartextHeaderWire()
    {
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, HeaderPayload);
        return LengthPrefixed(frame);
    }

    // The session's first command uses sequence 0, which the panel echoes.
    private static byte[] EncryptedReplyWire(DLSProNetInstruction reply) => EncryptedReplyWire(reply, 0x0000);

    private static byte[] EncryptedReplyWire(DLSProNetInstruction reply, ushort echoedSequence)
    {
        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        // The panel's reply instruction travels inside a console relay reply frame (command 0x0003).
        var relay = DlsConsoleFrame.Build(DlsConsoleFrame.RelayResponseCommand, reply.Encode(echoedSequence, 0x01));
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, relay);
        return framing.WriteFrame(frame).Value;
    }

    private static byte[] EncryptedConsoleWire(ushort command, byte[] body) =>
        EncryptedWire(InboundConsoleHeader, DlsConsoleFrame.Build(command, body));

    // What the session puts on the wire for a payload, using the default 0xCAFE console password.
    private static byte[] EncryptedClientWire(byte[] payload) =>
        EncryptedWire(new byte[] { 0x01, 0xCA, 0xFE }, payload);

    private static byte[] EncryptedWire(byte[] header, byte[] payload)
    {
        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        return framing.WriteFrame(TLinkFrameCodec.Encode(header, payload)).Value;
    }

    // A communicator-direct reply is a bare TLInstructionHelper frame — no 0x0007 relay wrapper.
    private static byte[] EncryptedDirectReplyWire(DLSProNetInstruction reply)
    {
        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        var direct = DlsConsoleFrame.BuildDirect(reply.Command, reply.Data.Span);
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, direct);
        return framing.WriteFrame(frame).Value;
    }

    private static byte[] LengthPrefixed(byte[] frame)
    {
        var wire = new byte[2 + frame.Length];
        wire[0] = (byte)(frame.Length >> 8);
        wire[1] = (byte)(frame.Length & 0xFF);
        frame.CopyTo(wire, 2);
        return wire;
    }
}
