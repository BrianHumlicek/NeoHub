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
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DSC.TLink.DLSProNet;
using DSC.TLink.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Drives <see cref="DLSProNetClient.ConnectAsync"/> over a real loopback TCP socket,
/// with a tiny server that replays the same SYNTHETIC device header as
/// <see cref="DLSProNetSessionTests"/> (fake KeyID 00 03 11 22 33 44). Confirms the
/// address-to-session path: TCP connect, the stream-to-pipe adapter, and the handshake
/// (the encrypted exchange itself is covered in-memory by DLSProNetSessionTests). No real
/// panel data is embedded.
/// </summary>
public class DLSProNetClientTests
{
    private static readonly byte[] HeaderPayload =
    {
        0x00, 0x30, 0xE0, 0x05, 0x05, 0x05, 0x05, 0x00, 0x27, 0x03, 0x29, 0x54, 0x01, 0x00, 0x01, 0x0A,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x03, 0x00, 0x00, 0x10, 0x03, 0x03,
        0x01, 0x03, 0x00, 0x00, 0x02, 0x04, 0x01, 0x06, 0x00, 0x03, 0x11, 0x22, 0x33, 0x44, 0x81, 0xAE,
        0x05, 0xB4,
    };

    private static readonly byte[] ExpectedKeyId = { 0x00, 0x03, 0x11, 0x22, 0x33, 0x44 };

    // Key that the fake KeyID derives to; matches DLSProNetSessionTests / DLSProNetReadWriteTests.
    private static readonly byte[] ExpectedKey =
    {
        0x20, 0x60, 0x04, 0x84, 0xE6, 0x80, 0x08, 0x39, 0x24, 0x42, 0x5C, 0x00, 0xD8, 0xB6, 0x31, 0xA2,
    };

    private static readonly byte[] InboundConsoleHeader = { 0x01, 0x00, 0x00 };

    private static byte[] CleartextHeaderWire()
    {
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, HeaderPayload);
        var wire = new byte[2 + frame.Length];
        wire[0] = (byte)(frame.Length >> 8);
        wire[1] = (byte)(frame.Length & 0xFF);
        frame.CopyTo(wire, 2);
        return wire;
    }

    // The panel's reply to the online handshake: a device header, encrypted (reuse HeaderPayload).
    private static byte[] EncryptedHeaderReplyWire()
    {
        using var framing = new DlsAesFraming();
        framing.ActivateEncryption(ExpectedKey);
        var frame = TLinkFrameCodec.Encode(InboundConsoleHeader, HeaderPayload);
        return framing.WriteFrame(frame).Value;
    }

    [Fact]
    public async Task Connects_over_tcp_and_activates_encryption()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // Server: accept, send the cleartext header, wait for the client's online-handshake
        // request, answer it with an encrypted device header, then hold the socket open.
        var serverTask = Task.Run(async () =>
        {
            using var server = await listener.AcceptTcpClientAsync(cts.Token);
            var stream = server.GetStream();
            await stream.WriteAsync(CleartextHeaderWire(), cts.Token);
            await stream.FlushAsync(cts.Token);

            // Drain the client's RequestToTransmitHeader before replying, so the reply lands after
            // the client is reading for it (request/response, as a real panel behaves).
            var scratch = new byte[256];
            await stream.ReadAsync(scratch, cts.Token);

            await stream.WriteAsync(EncryptedHeaderReplyWire(), cts.Token);
            await stream.FlushAsync(cts.Token);
            // Keep the connection open until the client has read and the test completes.
            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token).ContinueWith(_ => { });
        }, cts.Token);

        try
        {
            var result = await DLSProNetClient.ConnectAsync(
                IPAddress.Loopback, NullLoggerFactory.Instance, port, ct: cts.Token);

            Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Value.ToString() : null);
            await using var session = result.Value;

            Assert.Equal(ExpectedKeyId, session.DeviceHeader.KeyID);
            Assert.True(session.EncryptionActive);
        }
        finally
        {
            listener.Stop();
            await serverTask.ContinueWith(_ => { });
        }
    }

    [Fact]
    public async Task Connect_to_a_closed_port_fails_without_throwing()
    {
        // Bind then immediately release a port so nothing is listening on it.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int deadPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await DLSProNetClient.ConnectAsync(
            IPAddress.Loopback, NullLoggerFactory.Instance, deadPort, ct: cts.Token);

        Assert.True(result.IsFailure);
        Assert.Equal(TLinkErrorCode.Disconnected, result.Error!.Value.Code);
    }
}
