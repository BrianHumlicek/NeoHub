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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DSC.TLink.DLSProNet;
using DSC.TLink.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Drives the DLSProNet address read/write primitive end to end over an in-memory
/// pipe, asserting both the request bytes placed on the wire and the handling of the
/// panel's reply. Uses the synthetic device-header vectors (fake KeyID 00 03 11 22 33 44)
/// and arbitrary command codes / addresses — no real panel data.
/// </summary>
public class DLSProNetReadWriteTests
{
    private const ushort UploadCommand = 0x0007;
    private const ushort DownloadCommand = 0x0003;
    private const ushort DataResponse = (ushort)DLSProNetCommand.DataResponse; // 0x0020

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

    [Fact]
    public async Task Read_sends_address_and_count_then_returns_data()
    {
        var values = new byte[] { 0xAA, 0xBB, 0xCC, 0xDD };
        var reply = new DLSProNetInstruction(DataResponse, values);
        var pipe = TestDuplexPipe.WithInbound(CleartextHeaderWire().Concat(EncryptedReplyWire(reply)).ToArray());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var session = (await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token)).Value;
        await using var _ = session;
        var rw = new DLSProNetReadWrite(session);

        var read = await rw.ReadAsync(UploadCommand, DataResponse, address: 0x1234, count: 4, ct: cts.Token);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error!.Value.ToString() : null);
        Assert.Equal(values, read.Value);

        // The request on the wire: upload command, data = [addrHi][addrLo][count].
        var request = await DecodeOutboundAsync(pipe);
        Assert.Equal(UploadCommand, request.Command);
        Assert.Equal(new byte[] { 0x12, 0x34, 0x04 }, request.Data.ToArray());
    }

    [Fact]
    public async Task Write_sends_address_and_data_and_requires_ack()
    {
        var reply = new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty);
        var pipe = TestDuplexPipe.WithInbound(CleartextHeaderWire().Concat(EncryptedReplyWire(reply)).ToArray());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var session = (await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token)).Value;
        await using var _ = session;
        var rw = new DLSProNetReadWrite(session);

        var write = await rw.WriteAsync(DownloadCommand, address: 0x00A0, new byte[] { 0x11, 0x22 }, cts.Token);

        Assert.True(write.IsSuccess, write.IsFailure ? write.Error!.Value.ToString() : null);

        var request = await DecodeOutboundAsync(pipe);
        Assert.Equal(DownloadCommand, request.Command);
        Assert.Equal(new byte[] { 0x00, 0xA0, 0x11, 0x22 }, request.Data.ToArray());
    }

    [Fact]
    public async Task SelectPage_writes_page_byte_to_page_bank_address()
    {
        var reply = new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty);
        var pipe = TestDuplexPipe.WithInbound(CleartextHeaderWire().Concat(EncryptedReplyWire(reply)).ToArray());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var session = (await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token)).Value;
        await using var _ = session;
        var rw = new DLSProNetReadWrite(session);

        var result = await rw.SelectPageAsync(DownloadCommand, pageBankAddress: 0x0005, page: 0x02, cts.Token);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);

        var request = await DecodeOutboundAsync(pipe);
        Assert.Equal(DownloadCommand, request.Command);
        Assert.Equal(new byte[] { 0x00, 0x05, 0x02 }, request.Data.ToArray());
    }

    [Fact]
    public async Task Read_fails_on_unexpected_response_command()
    {
        var reply = new DLSProNetInstruction(0x0099, new byte[] { 0x01, 0x02, 0x03, 0x04 });
        var pipe = TestDuplexPipe.WithInbound(CleartextHeaderWire().Concat(EncryptedReplyWire(reply)).ToArray());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var session = (await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token)).Value;
        await using var _ = session;
        var rw = new DLSProNetReadWrite(session);

        var read = await rw.ReadAsync(UploadCommand, DataResponse, address: 0x1234, count: 4, ct: cts.Token);

        Assert.True(read.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, read.Error!.Value.Code);
    }

    [Fact]
    public async Task Read_fails_on_data_length_mismatch()
    {
        var reply = new DLSProNetInstruction(DataResponse, new byte[] { 0xAA, 0xBB, 0xCC }); // 3, not 4
        var pipe = TestDuplexPipe.WithInbound(CleartextHeaderWire().Concat(EncryptedReplyWire(reply)).ToArray());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var session = (await DLSProNetSession.CreateAsync(pipe, NullLoggerFactory.Instance, ct: cts.Token)).Value;
        await using var _ = session;
        var rw = new DLSProNetReadWrite(session);

        var read = await rw.ReadAsync(UploadCommand, DataResponse, address: 0x1234, count: 4, ct: cts.Token);

        Assert.True(read.IsFailure);
        Assert.Equal(TLinkErrorCode.PacketParseError, read.Error!.Value.Code);
    }

    // ---- helpers ----

    private static byte[] CleartextHeaderWire() => LengthPrefixed(TLinkFrameCodec.Encode(InboundConsoleHeader, HeaderPayload));

    private static byte[] EncryptedReplyWire(DLSProNetInstruction reply)
    {
        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        // The session's first (and here only) command uses sequence 0, which the panel echoes.
        // The panel's reply instruction travels inside a console relay reply frame (command 0x0003).
        var relay = DlsConsoleFrame.Build(DlsConsoleFrame.RelayResponseCommand, reply.Encode(0x0000, 0x01));
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, relay);
        return framing.WriteFrame(frame).Value;
    }

    private static async Task<DLSProNetInstruction> DecodeOutboundAsync(TestDuplexPipe pipe)
    {
        var outbound = await pipe.ReadOutboundAsync();

        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        var buffer = new ReadOnlySequence<byte>(outbound);
        Assert.True(framing.TryReadFrame(ref buffer, out var frame));
        Assert.True(frame.IsSuccess);

        var message = TLinkFrameCodec.Decode(frame.Value);
        Assert.True(message.IsSuccess, message.IsFailure ? message.Error!.Value.ToString() : null);

        // The instruction is wrapped in a console relay frame (command 0x0007).
        var relay = DlsConsoleFrame.Parse(message.Value.Payload.Span);
        Assert.True(relay.IsSuccess, relay.IsFailure ? relay.Error!.Value.ToString() : null);
        Assert.Equal(DlsConsoleFrame.RelayCommand, relay.Value.Command);

        var instruction = DLSProNetInstruction.Decode(relay.Value.Body);
        Assert.True(instruction.IsSuccess, instruction.IsFailure ? instruction.Error!.Value.ToString() : null);
        Assert.Equal(0x0000, instruction.Value.Sequence); // first command of the session
        return instruction.Value.Instruction;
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
