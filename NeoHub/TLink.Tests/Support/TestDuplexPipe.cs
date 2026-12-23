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

using System.Buffers;
using System.IO.Pipelines;

namespace DSC.TLink.Tests.Support;

/// <summary>
/// An in-memory <see cref="IDuplexPipe"/> for driving a transport in tests without a socket.
/// The readable side is pre-loaded with a fixed byte sequence and marked complete, so a
/// transport reads exactly those bytes and then sees end-of-stream. The writable side is a
/// real pipe whose bytes can be read back via <see cref="ReadOutboundAsync"/> to assert what
/// the transport sent.
/// </summary>
internal sealed class TestDuplexPipe : IDuplexPipe
{
    private readonly Pipe _outboundPipe;

    public PipeReader Input { get; }
    public PipeWriter Output { get; }

    private TestDuplexPipe(PipeReader input, Pipe outboundPipe)
    {
        Input = input;
        _outboundPipe = outboundPipe;
        Output = outboundPipe.Writer;
    }

    /// <summary>
    /// Build a pipe whose readable side already contains <paramref name="inbound"/> and is
    /// then completed, modelling a peer that sent those bytes and closed.
    /// </summary>
    public static TestDuplexPipe WithInbound(byte[] inbound)
    {
        var inboundPipe = new Pipe();
        // WriteAsync writes and flushes so the bytes are visible to the reader; then signal EOF.
        inboundPipe.Writer.WriteAsync(inbound).AsTask().GetAwaiter().GetResult();
        inboundPipe.Writer.Complete();

        return new TestDuplexPipe(inboundPipe.Reader, new Pipe());
    }

    /// <summary>
    /// Build a pipe that serves <paramref name="inbound"/> and then stays open and silent,
    /// modelling a connected peer that has nothing more to say.
    /// </summary>
    public static TestDuplexPipe WithOpenInbound(byte[] inbound)
    {
        var inboundPipe = new Pipe();
        inboundPipe.Writer.WriteAsync(inbound).AsTask().GetAwaiter().GetResult();
        return new TestDuplexPipe(inboundPipe.Reader, new Pipe());
    }

    /// <summary>
    /// Return the bytes the transport has written to the writable side so far. Intended to be
    /// called after an exchange has completed its send, so the bytes are already flushed.
    /// </summary>
    public async Task<byte[]> ReadOutboundAsync()
    {
        var result = await _outboundPipe.Reader.ReadAsync();
        var bytes = result.Buffer.ToArray();
        _outboundPipe.Reader.AdvanceTo(result.Buffer.End);
        return bytes;
    }
}
