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
using DSC.TLink.ITv2.Firmware;
using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Wire-layout and orchestration tests for the DRAFT ITv2 direct-push (Mode B) firmware set.
/// The expected byte vectors encode the layouts reverse-engineered from the CrossFire/victor
/// DSC-Neo server (TL280-firmware-RE-findings.md section 8). They are NOT confirmed against a
/// live panel; these tests guard that NeoHub's serialization matches the documented layout, not
/// that a panel accepts the push.
///
/// Each message serializes as [CommandHi][CommandLo][CommandSequence][payload...].
/// </summary>
public class FirmwarePushTests
{
    private static string Bytes(IMessageData message) =>
        BitConverter.ToString(MessageFactory.SerializeMessage(message).ToArray());

    [Fact]
    public void FirmwareAvailable_encodes_size_as_compact_integer()
    {
        // 1,219,072 = 0x12_9A00 (the real TL280 hexFileContents length). Compact: [len=03][12][9A][00].
        var msg = new FirmwareAvailable { ImageSize = 1_219_072, CommandSequence = 0x05 };
        Assert.Equal("03-00-05-03-12-9A-00", Bytes(msg));

        var round = Assert.IsType<FirmwareAvailable>(MessageFactory.DeserializeMessage(
            MessageFactory.SerializeMessage(msg).ToArray()));
        Assert.Equal(1_219_072u, round.ImageSize);
        Assert.Equal(0x05, round.CommandSequence);
    }

    [Fact]
    public void StartDownload_encodes_block_length_big_endian()
    {
        var msg = new StartDownload { BlockLength = 0x0100, CommandSequence = 0x06 };
        Assert.Equal("03-01-06-01-00", Bytes(msg));

        var round = Assert.IsType<StartDownload>(MessageFactory.DeserializeMessage(
            MessageFactory.SerializeMessage(msg).ToArray()));
        Assert.Equal(0x0100, round.BlockLength);
    }

    [Fact]
    public void FirmwareDataPacket_encodes_block_then_length_prefixed_data()
    {
        // [cmd 03 04][seq 07][block 00 01][len 00 03][data AA BB CC]
        var msg = new FirmwareDataPacket
        {
            BlockNumber = 1,
            Data = new byte[] { 0xAA, 0xBB, 0xCC },
            CommandSequence = 0x07,
        };
        Assert.Equal("03-04-07-00-01-00-03-AA-BB-CC", Bytes(msg));

        var round = Assert.IsType<FirmwareDataPacket>(MessageFactory.DeserializeMessage(
            MessageFactory.SerializeMessage(msg).ToArray()));
        Assert.Equal(1, round.BlockNumber);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, round.Data);
    }

    [Fact]
    public void DownloadComplete_and_CancelDownload_are_command_word_plus_sequence_only()
    {
        Assert.Equal("03-03-08", Bytes(new DownloadComplete { CommandSequence = 0x08 }));
        Assert.Equal("03-02-09", Bytes(new CancelDownload { CommandSequence = 0x09 }));
    }

    [Fact]
    public async Task PushAsync_sends_the_full_transaction_in_order_and_reconstructs_the_image()
    {
        var image = new byte[] { 1, 2, 3, 4, 5, 6, 7 };
        var session = new RecordingSession();

        var result = await FirmwarePushSequence.PushAsync(
            session, image, blockLength: 3, firstBlockNumber: 1);

        Assert.True(result.IsSuccess, result.Error?.ToString());

        // FirmwareAvailable, StartDownload, 3 data packets (3+3+1), DownloadComplete.
        Assert.Collection(session.Sent,
            m => Assert.IsType<FirmwareAvailable>(m),
            m => Assert.IsType<StartDownload>(m),
            m => Assert.IsType<FirmwareDataPacket>(m),
            m => Assert.IsType<FirmwareDataPacket>(m),
            m => Assert.IsType<FirmwareDataPacket>(m),
            m => Assert.IsType<DownloadComplete>(m));

        Assert.Equal((uint)image.Length, session.Sent.OfType<FirmwareAvailable>().Single().ImageSize);

        var packets = session.Sent.OfType<FirmwareDataPacket>().ToList();
        Assert.Equal(new ushort[] { 1, 2, 3 }, packets.Select(p => p.BlockNumber).ToArray());
        Assert.Equal(image, packets.SelectMany(p => p.Data).ToArray());
    }

    [Fact]
    public async Task PushAsync_sends_CancelDownload_when_a_data_packet_is_rejected()
    {
        var image = new byte[] { 1, 2, 3, 4 };
        // Reject the first data packet.
        var session = new RecordingSession(rejectOn: m => m is FirmwareDataPacket);

        var result = await FirmwarePushSequence.PushAsync(session, image, blockLength: 2);

        Assert.True(result.IsFailure);
        Assert.Equal(TLinkErrorCode.FirmwareError, result.Error!.Value.Code);
        Assert.Contains(session.Sent, m => m is CancelDownload);
        Assert.DoesNotContain(session.Sent, m => m is DownloadComplete);
    }

    /// <summary>Minimal in-memory IITv2Session that records sent messages and acknowledges them.</summary>
    private sealed class RecordingSession : IITv2Session
    {
        private readonly Func<IMessageData, bool>? _rejectOn;
        public RecordingSession(Func<IMessageData, bool>? rejectOn = null) => _rejectOn = rejectOn;

        public List<IMessageData> Sent { get; } = new();
        public string SessionId => "test";

        public Task<Result<IMessageData>> SendAsync(IMessageData message, CancellationToken ct = default)
        {
            Sent.Add(message);
            if (_rejectOn is not null && _rejectOn(message))
            {
                IMessageData err = new CommandError
                {
                    NackCommand = ITv2Command.Upgrade_Firmware_Data_Packet,
                    NackCode = ITv2NackCode.InvalidCommand,
                };
                return Task.FromResult(Result<IMessageData>.Ok(err));
            }
            return Task.FromResult(Result<IMessageData>.Ok(message));
        }

        public async IAsyncEnumerable<IMessageData> GetNotificationsAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
