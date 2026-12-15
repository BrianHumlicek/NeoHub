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
/// Issue #59: panel clock read/write messages (0x0731 request, 0x4731 response, 0x0741 write).
/// The DateTime fields use the same 4-byte packed format as the panel time broadcast, and the
/// write path depends on the serializer fix from #58.
/// Expected packed bytes were computed independently from the documented layout:
/// hour bits 31-27, minute 26-21, second 20-15, year-2000 14-9, month 8-5, day 4-0, big endian.
/// The command word is big endian and precedes the payload; the request and write carry the
/// CommandSequence byte first, the response carries none.
/// </summary>
public class TimeAndDateMessageTests
{
    // 2026-12-09 15:56:33 packs to 7F 10 B5 89 (the write value from issue #59).
    private static readonly DateTime SampleDateTime = new(2026, 12, 9, 15, 56, 33);
    private static readonly byte[] SamplePacked = { 0x7F, 0x10, 0xB5, 0x89 };

    [Fact]
    public void Read_request_serializes_to_command_word_and_sequence_only()
    {
        var message = new ConfigurationReadTimeAndDate { CommandSequence = 0x05 };

        var bytes = MessageFactory.SerializeMessage(message).ToArray();

        // 0x0731 command word, then the CommandSequence, then nothing.
        Assert.Equal(new byte[] { 0x07, 0x31, 0x05 }, bytes);
    }

    [Fact]
    public void Write_serializes_to_command_word_sequence_and_packed_datetime()
    {
        var message = new ConfigurationWriteTimeAndDate
        {
            CommandSequence = 0x05,
            DateTime = SampleDateTime
        };

        var bytes = MessageFactory.SerializeMessage(message).ToArray();

        var expected = new byte[] { 0x07, 0x41, 0x05, 0x7F, 0x10, 0xB5, 0x89 };
        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void Response_deserializes_packed_datetime()
    {
        // 0x4731 command word followed by the 4-byte packed clock value.
        var frame = new byte[] { 0x47, 0x31, 0x7F, 0x10, 0xB5, 0x89 };

        var message = Assert.IsType<TimeAndDateResponse>(MessageFactory.DeserializeMessage(frame));

        Assert.Equal(SampleDateTime, message.DateTime);
    }

    [Fact]
    public void Write_datetime_is_inverse_of_response_read()
    {
        // The write payload (after the CommandSequence) and the response payload share the
        // same packed format, so a value written and then read back must be unchanged.
        var write = new ConfigurationWriteTimeAndDate { CommandSequence = 0x11, DateTime = SampleDateTime };

        var writeBytes = MessageFactory.SerializeMessage(write).ToArray();
        // Strip the 0x0741 command word and the CommandSequence byte to leave the packed value.
        var packed = writeBytes[3..];
        Assert.Equal(SamplePacked, packed);

        var responseFrame = new byte[] { 0x47, 0x31 }.Concat(packed).ToArray();
        var response = Assert.IsType<TimeAndDateResponse>(MessageFactory.DeserializeMessage(responseFrame));
        Assert.Equal(SampleDateTime, response.DateTime);
    }

    [Theory]
    [InlineData(2000, 1, 1, 0, 0, 0, 0x00, 0x00, 0x00, 0x21)]
    [InlineData(2063, 12, 31, 23, 59, 59, 0xBF, 0x7D, 0xFF, 0x9F)]
    public void Write_covers_the_range_endpoints(
        int year, int month, int day, int hour, int minute, int second,
        byte b0, byte b1, byte b2, byte b3)
    {
        var message = new ConfigurationWriteTimeAndDate
        {
            CommandSequence = 0x00,
            DateTime = new DateTime(year, month, day, hour, minute, second)
        };

        var bytes = MessageFactory.SerializeMessage(message).ToArray();

        Assert.Equal(new byte[] { 0x07, 0x41, 0x00, b0, b1, b2, b3 }, bytes);
    }
}
