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

using DSC.TLink.ITv2.Messages;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Wire-layout tests for the Tier 1 ITv2 status/notification message records. Expected byte vectors
/// encode the layouts derived from the CrossFire/victor DSC-Neo server reference classes
/// (EntryDelayNotificationMessage, CommandOutputActivationMessage,
/// PartitionAlarmInMemoryNotificationMessage, PartitionTroubleStatusNotificationMessage).
///
/// These are inbound notifications (IMessageData, no CommandSequence), so each serializes as
/// [CommandHi][CommandLo][payload...]. The tests guard that NeoHub's serialization round-trips and
/// matches the documented layout; they are not confirmation against a live panel capture.
/// </summary>
public class Tier1StatusMessageTests
{
    private static string Bytes(IMessageData message) =>
        BitConverter.ToString(MessageFactory.SerializeMessage(message).ToArray());

    private static T RoundTrip<T>(T message) where T : IMessageData =>
        Assert.IsType<T>(MessageFactory.DeserializeMessage(
            MessageFactory.SerializeMessage(message).ToArray()));

    [Fact]
    public void EntryDelay_encodes_partition_status_and_duration()
    {
        // 0x0231 | partition 1 (compact 01-01) | status NormalEntryDelay (01) | duration 30=0x1E (compact 01-1E)
        var msg = new NotificationEntryDelay
        {
            Partition = 1,
            Status = NotificationEntryDelay.EntryDelayStatusEnum.NormalEntryDelay,
            DurationInSeconds = 30,
        };
        Assert.Equal("02-31-01-01-01-01-1E", Bytes(msg));

        var round = RoundTrip(msg);
        Assert.Equal(1, round.Partition);
        Assert.Equal(NotificationEntryDelay.EntryDelayStatusEnum.NormalEntryDelay, round.Status);
        Assert.Equal(30, round.DurationInSeconds);
        Assert.True(round.IsActive);
        Assert.False(round.HasAlarmsInMemory);
        Assert.Equal(TimeSpan.FromSeconds(30), round.Duration);
    }

    [Fact]
    public void EntryDelay_stopped_is_not_active()
    {
        var msg = new NotificationEntryDelay
        {
            Partition = 2,
            Status = NotificationEntryDelay.EntryDelayStatusEnum.EntryDelayStopped,
            DurationInSeconds = 0,
        };
        // partition 2 (01-02) | status Stopped (00) | duration 0 -> compact keeps one byte: [01][00]
        Assert.Equal("02-31-01-02-00-01-00", Bytes(msg));
        Assert.False(RoundTrip(msg).IsActive);
    }

    [Fact]
    public void CommandOutputActivation_encodes_bitmask_output_and_status()
    {
        // 0x0244 | len 01 + mask 01 (partition 1) | output 1 (compact 01-01) | status On (01)
        var msg = new NotificationCommandOutputActivationExtended
        {
            PartitionBitMask = new byte[] { 0x01 },
            OutputNumber = 1,
            Status = NotificationCommandOutputActivationExtended.OutputStatusEnum.On,
        };
        Assert.Equal("02-44-01-01-01-01-01", Bytes(msg));

        var round = RoundTrip(msg);
        Assert.Equal(1, round.OutputNumber);
        Assert.True(round.IsOn);
        Assert.Equal(new[] { 1 }, round.Partitions);
    }

    [Fact]
    public void CommandOutputActivation_decodes_multi_partition_bitmask()
    {
        // mask byte 0x05 = bits 0 and 2 set -> partitions 1 and 3
        var msg = new NotificationCommandOutputActivationExtended
        {
            PartitionBitMask = new byte[] { 0x05 },
            OutputNumber = 2,
            Status = NotificationCommandOutputActivationExtended.OutputStatusEnum.Off,
        };
        var round = RoundTrip(msg);
        Assert.Equal(new[] { 1, 3 }, round.Partitions);
        Assert.False(round.IsOn);
    }

    [Fact]
    public void PartitionAlarmMemory_encodes_partition_and_status()
    {
        // 0x023C | partition 2 (compact 01-02) | status AlarmInMemory (01)
        var msg = new NotificationPartitionAlarmMemory
        {
            Partition = 2,
            Status = NotificationPartitionAlarmMemory.AlarmMemoryStatusEnum.AlarmInMemory,
        };
        Assert.Equal("02-3C-01-02-01", Bytes(msg));

        var round = RoundTrip(msg);
        Assert.Equal(2, round.Partition);
        Assert.True(round.HasAlarmInMemory);
    }

    [Fact]
    public void PartitionTroubleStatus_encodes_partition_and_status()
    {
        // 0x023F | partition 1 (compact 01-01) | status TroublesPresent (01)
        var msg = new NotificationPartitionTroubleStatus
        {
            Partition = 1,
            Status = NotificationPartitionTroubleStatus.TroubleStatusEnum.TroublesPresent,
        };
        Assert.Equal("02-3F-01-01-01", Bytes(msg));

        var round = RoundTrip(msg);
        Assert.Equal(1, round.Partition);
        Assert.True(round.HasTrouble);
    }
}
