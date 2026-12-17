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

using System.IO.Pipelines;

namespace DSC.TLink.Tests.Support;

/// <summary>
/// An in-memory <see cref="IDuplexPipe"/> for driving a transport in tests without a socket.
/// The readable side is pre-loaded with a fixed byte sequence and marked complete, so a
/// transport reads exactly those bytes and then sees end-of-stream. The writable side is a
/// throwaway sink for anything the transport sends back.
/// </summary>
internal sealed class TestDuplexPipe : IDuplexPipe
{
    public PipeReader Input { get; }
    public PipeWriter Output { get; }

    private TestDuplexPipe(PipeReader input, PipeWriter output)
    {
        Input = input;
        Output = output;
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

        return new TestDuplexPipe(inboundPipe.Reader, new Pipe().Writer);
    }
}
