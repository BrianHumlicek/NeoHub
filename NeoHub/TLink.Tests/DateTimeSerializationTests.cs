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
using DSC.TLink.Serialization;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Issue #58: DateTime properties were read but silently dropped on write.
/// The read path is in live use (panel time broadcasts), so these tests hold the
/// write path to being its exact inverse.
/// Expected bytes were computed independently from the documented layout:
/// hour bits 31-27, minute 26-21, second 20-15, year-2000 14-9, month 8-5, day 4-0, big endian.
/// </summary>
public class DateTimeSerializationTests
{
    [Theory]
    [InlineData(2026, 12, 11, 14, 35, 7, "74-63-B5-8B")]
    [InlineData(2000, 1, 1, 0, 0, 0, "00-00-00-21")]
    [InlineData(2063, 12, 31, 23, 59, 59, "BF-7D-FF-9F")]
    public void Writes_the_packed_DateTime(int year, int month, int day, int hour, int minute, int second, string expected)
    {
        var message = new NotificationDateTimeBroadcast { DateTime = new DateTime(year, month, day, hour, minute, second) };

        var payload = BinarySerializer.Serialize(message);

        Assert.Equal(expected, BitConverter.ToString(payload.ToArray()));
    }

    [Theory]
    [InlineData(2026, 12, 11, 14, 35, 7)]
    [InlineData(2000, 1, 1, 0, 0, 0)]
    [InlineData(2063, 12, 31, 23, 59, 59)]
    [InlineData(2024, 2, 29, 12, 0, 30)]
    public void Write_is_the_inverse_of_read(int year, int month, int day, int hour, int minute, int second)
    {
        var original = new NotificationDateTimeBroadcast { DateTime = new DateTime(year, month, day, hour, minute, second) };

        var bytes = MessageFactory.SerializeMessage(original);
        var roundTripped = MessageFactory.DeserializeMessage(bytes.ToArray());

        Assert.Equal(original, roundTripped);
    }

    [Fact]
    public void DateTime_after_other_fields_round_trips_in_place()
    {
        // ProgrammingLeadInOut has four fields before its DateTime. Before the fix the
        // serialized message was 4 bytes short and could not be read back.
        var original = new ProgrammingLeadInOut
        {
            Partition = 1,
            Programming = ProgrammingLeadInOut.ProgrammingType.LeadOut,
            UserCode = 40,
            Access = ProgrammingLeadInOut.ProgrammingLeadInOutAccess.Dls,
            DateTime = new DateTime(2026, 12, 11, 14, 35, 7),
        };

        var bytes = MessageFactory.SerializeMessage(original);
        var roundTripped = MessageFactory.DeserializeMessage(bytes.ToArray());

        Assert.Equal(original, roundTripped);
        Assert.Equal("74-63-B5-8B", BitConverter.ToString(bytes.ToArray(), bytes.Count - 4));
    }

    [Theory]
    [InlineData(1999)]
    [InlineData(2064)]
    public void Year_outside_2000_to_2063_throws_instead_of_writing_garbage(int year)
    {
        var message = new NotificationDateTimeBroadcast { DateTime = new DateTime(year, 6, 15, 12, 0, 0) };

        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => BinarySerializer.Serialize(message));
    }

    [Fact]
    public void Nullable_DateTime_properties_are_rejected()
    {
        // The panel format has no null value, so DateTime? is not supported.
        var ex = Assert.Throws<NotSupportedException>(() => BinarySerializer.Serialize(new NullableDateTimeMessage()));
        Assert.Contains(nameof(NullableDateTimeMessage.When), ex.Message);
    }

    private record NullableDateTimeMessage : IMessageData
    {
        public DateTime? When { get; init; }
    }
}
