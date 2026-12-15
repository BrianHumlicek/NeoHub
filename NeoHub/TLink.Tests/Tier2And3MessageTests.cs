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
/// Wire-layout tests for the Tier 2/3 ITv2 message records (virtual keypad and partition bypass/busy
/// notifications). Byte vectors encode layouts derived from the CrossFire/victor DSC-Neo server
/// reference classes and are not confirmed against a live capture. The panel clock (0x0731/0x4731/
/// 0x0741) and the DateTime serializer write fix landed separately on master (issues #58/#59) and are
/// covered by TimeAndDateMessageTests.
/// </summary>
public class Tier2And3MessageTests
{
    private static string Bytes(IMessageData message) =>
        BitConverter.ToString(MessageFactory.SerializeMessage(message).ToArray());

    private static T RoundTrip<T>(T message) where T : IMessageData =>
        Assert.IsType<T>(MessageFactory.DeserializeMessage(
            MessageFactory.SerializeMessage(message).ToArray()));

    // ── Virtual keypad (0x0F00–0x0F04), all IMessageData (no CommandSequence) ──

    [Fact]
    public void VirtualKeypadControl_encodes_partition_keypad_mode()
    {
        var msg = new VirtualKeypadControl { PartitionNumber = 1, KeypadNumber = 1, KeypadMode = 0 };
        Assert.Equal("0F-00-01-01-01-01-00", Bytes(msg));
        var round = RoundTrip(msg);
        Assert.Equal(1, round.PartitionNumber);
        Assert.Equal(1, round.KeypadNumber);
    }

    [Fact]
    public void KeyPressed_encodes_partition_keypad_key()
    {
        var msg = new NotificationKeyPressed { PartitionNumber = 1, KeypadNumber = 1, Key = 0x05 };
        Assert.Equal("0F-01-01-01-01-01-05", Bytes(msg));
        Assert.Equal(0x05, RoundTrip(msg).Key);
    }

    [Fact]
    public void LcdCursor_encodes_type_line_column()
    {
        var msg = new NotificationLcdCursor
        {
            PartitionNumber = 1, KeypadNumber = 1, CursorType = 2, LineNumber = 1, ColumnNumber = 5,
        };
        Assert.Equal("0F-03-01-01-01-01-02-01-05", Bytes(msg));
        var round = RoundTrip(msg);
        Assert.Equal((byte)2, round.CursorType);
        Assert.Equal((byte)5, round.ColumnNumber);
    }

    [Fact]
    public void LedStatus_encodes_led_and_status()
    {
        var msg = new NotificationLedStatus { PartitionNumber = 1, KeypadNumber = 1, LedNumber = 1, Status = 1 };
        Assert.Equal("0F-04-01-01-01-01-01-01", Bytes(msg));
    }

    [Fact]
    public void LcdUpdate_encodes_displaytype_header_and_trailing_data()
    {
        var msg = new NotificationLcdUpdate
        {
            PartitionNumber = 1,
            KeypadNumber = 1,
            DisplayType = new byte[] { 0x00 },
            LineNumber = 1,
            ColumnNumber = 1,
            DataLength = 4,
            DataFormat = 0,
            Data = new byte[] { 0x48, 0x4F, 0x4D, 0x45 }, // "HOME"
        };
        Assert.Equal("0F-02-01-01-01-01-01-00-01-01-04-00-48-4F-4D-45", Bytes(msg));

        var round = RoundTrip(msg);
        Assert.Equal((byte)4, round.DataLength);
        Assert.Equal(new byte[] { 0x48, 0x4F, 0x4D, 0x45 }, round.Data);
    }

    // ── Partition bypass / busy notifications (0x0240 / 0x0241) ──

    [Fact]
    public void PartitionBypassStatus_encodes_partition_and_status()
    {
        var msg = new NotificationPartitionBypassStatus
        {
            Partition = 1,
            Status = NotificationPartitionBypassStatus.BypassStatusEnum.ZonesAreBypassed,
        };
        Assert.Equal("02-40-01-01-01", Bytes(msg));
        Assert.True(RoundTrip(msg).HasBypassedZones);
    }

    [Fact]
    public void PartitionBusyStatus_encodes_partition_and_status()
    {
        var msg = new NotificationPartitionBusyStatus
        {
            Partition = 1,
            Status = NotificationPartitionBusyStatus.BusyStatusEnum.Busy,
        };
        Assert.Equal("02-41-01-01-01", Bytes(msg));
        Assert.True(RoundTrip(msg).IsBusy);
    }
}
