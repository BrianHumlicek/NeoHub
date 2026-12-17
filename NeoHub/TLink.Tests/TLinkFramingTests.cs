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
using System.Threading;
using System.Threading.Tasks;
using DSC.TLink.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Characterization tests for the shared TLink link layer (the byte-stuffed
/// <c>[header] 7E [body] 7F</c> frame). These pin the parse/unstuff/reject behaviour that both
/// ITv2 and DLSProNet build on, so the planned split of the frame codec from its transport
/// binding can be verified to preserve it.
/// </summary>
public class TLinkFramingTests
{
    private static async Task<Result<TLinkMessage>> ReadOneAsync(byte[] wire)
    {
        var pipe = TestDuplexPipe.WithInbound(wire);
        var transport = new TLinkTransport(pipe, NullLogger<TLinkTransport>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await transport.ReadMessageAsync(cts.Token);
    }

    [Fact]
    public async Task Splits_header_and_payload_on_delimiters()
    {
        // 49 49 | 7E | 01 02 03 | 7F
        var wire = new byte[] { 0x49, 0x49, 0x7E, 0x01, 0x02, 0x03, 0x7F };

        var result = await ReadOneAsync(wire);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0x49, 0x49 }, result.Value.Header.ToArray());
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, result.Value.Payload.ToArray());
    }

    [Fact]
    public async Task Unstuffs_escaped_bytes_in_payload()
    {
        // payload 01 7E 02 7F 03 7D 04 is stuffed as 01 7D01 02 7D02 03 7D00 04
        var wire = new byte[]
        {
            0x49, 0x7E,
            0x01, 0x7D, 0x01, 0x02, 0x7D, 0x02, 0x03, 0x7D, 0x00, 0x04,
            0x7F
        };

        var result = await ReadOneAsync(wire);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
        Assert.Equal(new byte[] { 0x01, 0x7E, 0x02, 0x7F, 0x03, 0x7D, 0x04 }, result.Value.Payload.ToArray());
    }

    [Fact]
    public async Task Rejects_frame_missing_header_delimiter()
    {
        // No 0x7E before the terminating 0x7F.
        var wire = new byte[] { 0x01, 0x02, 0x03, 0x7F };

        var result = await ReadOneAsync(wire);

        Assert.True(result.IsFailure);
        Assert.Equal(TLinkErrorCode.FramingError, result.Error!.Value.Code);
    }

    [Fact]
    public async Task Rejects_unknown_escape_value()
    {
        // 7D 03 is not a valid escape — only 7D 00/01/02 are defined.
        var wire = new byte[] { 0x49, 0x7E, 0x01, 0x7D, 0x03, 0x7F };

        var result = await ReadOneAsync(wire);

        Assert.True(result.IsFailure);
        Assert.Equal(TLinkErrorCode.EncodingError, result.Error!.Value.Code);
    }
}
