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
/// Issue #50: entry delay notification (0x0231).
/// The capture vectors are the payloads a live panel sent (HS2032 1.37 / TL280E 5.51, 30 s delay).
/// </summary>
public class EntryDelayMessageTests
{
    private static NotificationEntryDelay Decode(params byte[] payload) =>
        Assert.IsType<NotificationEntryDelay>(
            MessageFactory.DeserializeMessage(new byte[] { 0x02, 0x31 }.Concat(payload).ToArray()));

    [Fact]
    public void Captured_door_open_decodes_as_active_normal_delay()
    {
        var msg = Decode(0x01, 0x01, 0x01, 0x01, 0x1E);

        Assert.Equal(1, msg.Partition);
        Assert.Equal(NotificationEntryDelay.EntryDelayStatusEnum.NormalEntryDelay, msg.Status);
        Assert.Equal(30, msg.DurationInSeconds);
        Assert.Equal(TimeSpan.FromSeconds(30), msg.Duration);
        Assert.True(msg.IsActive);
        Assert.False(msg.IsUrgent);
        Assert.False(msg.HasAlarmsInMemory);
    }

    [Fact]
    public void Captured_last_ten_seconds_decodes_as_active_urgency()
    {
        var msg = Decode(0x01, 0x01, 0x03, 0x01, 0x0A);

        Assert.Equal(1, msg.Partition);
        Assert.Equal(NotificationEntryDelay.EntryDelayStatusEnum.EntryDelayUrgency, msg.Status);
        Assert.Equal(10, msg.DurationInSeconds);
        Assert.True(msg.IsActive);
        Assert.True(msg.IsUrgent);
        Assert.False(msg.HasAlarmsInMemory);
    }

    // Values not seen in a capture.
    [Theory]
    [InlineData(0x00, false, false)]
    [InlineData(0x02, true, true)]
    [InlineData(0xFF, false, false)]
    public void Other_status_values_decode(byte status, bool isActive, bool hasAlarmsInMemory)
    {
        var msg = Decode(0x01, 0x02, status, 0x01, 0x00);

        Assert.Equal(2, msg.Partition);
        Assert.Equal(isActive, msg.IsActive);
        Assert.Equal(hasAlarmsInMemory, msg.HasAlarmsInMemory);
    }

    [Fact]
    public void Serializes_to_the_captured_bytes()
    {
        var msg = new NotificationEntryDelay
        {
            Partition = 1,
            Status = NotificationEntryDelay.EntryDelayStatusEnum.NormalEntryDelay,
            DurationInSeconds = 30,
        };

        Assert.Equal("02-31-01-01-01-01-1E",
            BitConverter.ToString(MessageFactory.SerializeMessage(msg).ToArray()));
    }
}
