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
using System.Threading;
using System.Threading.Tasks;
using DSC.TLink.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Drives the DLSProNet section-number-ID read/write instruction layer against a fake
/// session, asserting the exact request bytes placed on the wire and the handling of the
/// panel's reply (data-response split, ACK, failures). Synthetic section numbers and command
/// codes only - no panel data.
/// </summary>
public class SectionNumberReadWriteTests
{
    private const ushort UploadCommand = 0x0007;
    private const ushort DownloadCommand = 0x0003;
    private const ushort DataResponse = (ushort)DLSProNetCommand.DataResponse;

    /// <summary>A fake session that records each request and returns queued replies.</summary>
    private sealed class FakeSession : IDLSProNetSession
    {
        private readonly Queue<Result<DLSProNetInstruction>> _replies = new();

        /// <summary>Requests sent through the relayed (panel-tunnel) path.</summary>
        public List<DLSProNetInstruction> Requests { get; } = new();

        /// <summary>Requests sent through the direct (communicator) path.</summary>
        public List<DLSProNetInstruction> DirectRequests { get; } = new();

        public void EnqueueReply(DLSProNetInstruction reply) =>
            _replies.Enqueue(Result<DLSProNetInstruction>.Ok(reply));

        public DeviceHeader DeviceHeader => throw new NotSupportedException();
        public bool EncryptionActive => true;
        public bool UsesShortLegacyFraming => false;

        public Task<Result<DLSProNetInstruction>> SendCommandAsync(DLSProNetInstruction request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(_replies.Dequeue());
        }

        public Task<Result<DLSProNetInstruction>> SendDirectCommandAsync(DLSProNetInstruction request, CancellationToken ct = default)
        {
            DirectRequests.Add(request);
            return Task.FromResult(_replies.Dequeue());
        }

        public Task<Result<ReadOnlyMemory<byte>>> ExchangeAsync(ReadOnlyMemory<byte> commandPayload, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result<DLSProNetInstruction>> NopAsync(
            DlsOptionTransport transport = DlsOptionTransport.PanelTunnel, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result> PrimeAfterOnlineAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Read_sends_range_collection_and_splits_response_by_length()
    {
        var session = new FakeSession();
        // Response = item A (2 bytes) then item B (3 bytes).
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[] { 0xAA, 0xBB, 0x11, 0x22, 0x33 }));
        var rw = new SectionNumberReadWrite(session);

        var items = new[]
        {
            new SectionNumberReadItem { Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } }, Length = 2 },
            new SectionNumberReadItem { Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x0100 }, Index = 3 }, Length = 3 },
        };

        var read = await rw.ReadAsync(UploadCommand, DataResponse, items);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, read.Value[0]);
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, read.Value[1]);

        // Request data = collection bytes: 00 13 20 | 01 01 00 02 (second range: IndexIsUsed, index-1=2).
        var request = Assert.Single(session.Requests);
        Assert.Equal(UploadCommand, request.Command);
        Assert.Equal(new byte[] { 0x00, 0x13, 0x20, 0x01, 0x01, 0x00, 0x02 }, request.Data.ToArray());
    }

    [Fact]
    public async Task Direct_read_uses_the_communicator_path_not_the_relay()
    {
        // A communicator (IP-module) option read: the request goes out as a DIRECT frame (not the
        // 0x0007 relay), with the communicator's own command code 0xE009 and a 0x0020 data response.
        // The two 4-byte values here are the IP module's firmware-version words (generic DSC firmware
        // identifiers), modelling the real E0-09 firmware read from a decrypted DLS session.
        const ushort CommunicatorUpload = 0xE009;
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(
            DataResponse, new byte[] { 0x05, 0x00, 0x04, 0x11, 0x05, 0x40, 0x04, 0x02 }));
        var rw = new SectionNumberReadWrite(session, DlsOptionTransport.CommunicatorDirect);

        var items = new[]
        {
            new SectionNumberReadItem { Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x03DB } }, Length = 4 },
            new SectionNumberReadItem { Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x03DE } }, Length = 4 },
        };

        var read = await rw.ReadAsync(CommunicatorUpload, DataResponse, items);

        Assert.True(read.IsSuccess, read.IsFailure ? read.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0x05, 0x00, 0x04, 0x11 }, read.Value[0]);
        Assert.Equal(new byte[] { 0x05, 0x40, 0x04, 0x02 }, read.Value[1]);

        // It went through the DIRECT path, not the relayed one, carrying the communicator command code.
        Assert.Empty(session.Requests);
        var request = Assert.Single(session.DirectRequests);
        Assert.Equal(CommunicatorUpload, request.Command);
        // Two single-section ranges concatenated: 00 03 DB | 00 03 DE.
        Assert.Equal(new byte[] { 0x00, 0x03, 0xDB, 0x00, 0x03, 0xDE }, request.Data.ToArray());
    }

    [Fact]
    public async Task Read_fails_on_unexpected_response_command()
    {
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(0x00AB, new byte[] { 0x00 }));
        var rw = new SectionNumberReadWrite(session);

        var read = await rw.ReadAsync(UploadCommand, DataResponse, new[]
        {
            new SectionNumberReadItem { Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } }, Length = 1 },
        });

        Assert.True(read.IsFailure);
    }

    [Fact]
    public async Task Read_fails_on_length_mismatch()
    {
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DataResponse, new byte[] { 0xAA })); // expected 2
        var rw = new SectionNumberReadWrite(session);

        var read = await rw.ReadAsync(UploadCommand, DataResponse, new[]
        {
            new SectionNumberReadItem { Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } }, Length = 2 },
        });

        Assert.True(read.IsFailure);
    }

    [Fact]
    public async Task Write_sends_range_then_value_and_requires_ack()
    {
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty));
        var rw = new SectionNumberReadWrite(session);

        var write = await rw.WriteAsync(DownloadCommand, new[]
        {
            new SectionNumberWriteItem
            {
                Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } },
                Value = new byte[] { 0xDE, 0xAD },
            },
        });

        Assert.True(write.IsSuccess, write.IsFailure ? write.Error!.Value.ToString() : null);
        var request = Assert.Single(session.Requests);
        Assert.Equal(DownloadCommand, request.Command);
        // 00 13 20 (range, flags 0) then value DE AD.
        Assert.Equal(new byte[] { 0x00, 0x13, 0x20, 0xDE, 0xAD }, request.Data.ToArray());
    }

    [Fact]
    public async Task Write_with_mask_sets_flag_and_interleaves_mask_and_value()
    {
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(DLSProNetCommand.ACK, ReadOnlyMemory<byte>.Empty));
        var rw = new SectionNumberReadWrite(session);

        var write = await rw.WriteAsync(DownloadCommand, new[]
        {
            new SectionNumberWriteItem
            {
                Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } },
                Value = new byte[] { 0xDE, 0xAD },
                Mask = new byte[] { 0x0F, 0xF0 },
            },
        });

        Assert.True(write.IsSuccess, write.IsFailure ? write.Error!.Value.ToString() : null);
        var request = Assert.Single(session.Requests);
        // Range flags gain MaskIsUsed (0x80), then interleaved mask,value pairs: 0F DE F0 AD.
        Assert.Equal(new byte[] { 0x80, 0x13, 0x20, 0x0F, 0xDE, 0xF0, 0xAD }, request.Data.ToArray());
    }

    [Fact]
    public async Task Write_fails_when_not_acked()
    {
        var session = new FakeSession();
        session.EnqueueReply(new DLSProNetInstruction(0x00AB, ReadOnlyMemory<byte>.Empty));
        var rw = new SectionNumberReadWrite(session);

        var write = await rw.WriteAsync(DownloadCommand, new[]
        {
            new SectionNumberWriteItem
            {
                Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } },
                Value = new byte[] { 0x01 },
            },
        });

        Assert.True(write.IsFailure);
    }

    [Fact]
    public async Task Rejects_multi_section_ranges()
    {
        var session = new FakeSession();
        var rw = new SectionNumberReadWrite(session);

        await Assert.ThrowsAsync<ArgumentException>(() => rw.ReadAsync(UploadCommand, DataResponse, new[]
        {
            new SectionNumberReadItem
            {
                Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 }, SectionNumberCount = 2 },
                Length = 1,
            },
        }));
    }

    [Fact]
    public async Task Write_rejects_mask_length_mismatch()
    {
        var session = new FakeSession();
        var rw = new SectionNumberReadWrite(session);

        await Assert.ThrowsAsync<ArgumentException>(() => rw.WriteAsync(DownloadCommand, new[]
        {
            new SectionNumberWriteItem
            {
                Range = new SectionNumberIdRange { SectionNumbers = new ushort[] { 0x1320 } },
                Value = new byte[] { 0x01, 0x02 },
                Mask = new byte[] { 0xFF },
            },
        }));
    }
}
