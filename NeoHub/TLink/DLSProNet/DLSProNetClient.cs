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
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// Opens a DLSProNet session over TCP. DLS is the initiator: it connects to the
/// panel's TLink port (3062 by default), and the panel immediately answers with its
/// cleartext device header, from which the session derives the AES key. This is the
/// public entry point a host uses to go from an address to a ready
/// <see cref="DlsPanelSession"/>; the wire transport, framing and instruction layer
/// stay internal to the library.
/// </summary>
public static class DLSProNetClient
{
    /// <summary>The panel's default DLSProNet/TLink listening port.</summary>
    public const int DefaultPort = 3062;

    /// <summary>
    /// Connect to a panel and complete the DLSProNet handshake. The returned session
    /// owns the socket and closes it when disposed. On any connect or handshake failure
    /// the socket is closed and a failed <see cref="Result{T}"/> is returned rather than
    /// throwing.
    ///
    /// <paramref name="consolePassword"/> is the TLink console-session password (the panel's
    /// "Remote Access" / DLS console code, DSC default 0xCAFE) that authenticates the console
    /// session during bring-online. It is distinct from the panel installer code used to
    /// program options. TODO: it currently defaults to the DSC factory value; migrate it to a
    /// per-connection setting (alongside ConnectionSettings.InstallerCode) and/or a user prompt
    /// so non-default panels can connect.
    /// </summary>
    public static async Task<Result<DlsPanelSession>> ConnectAsync(
        IPAddress address,
        ILoggerFactory loggerFactory,
        int port = DefaultPort,
        ushort consolePassword = 0xCAFE,
        CancellationToken ct = default)
    {
        var tcpClient = new TcpClient();
        try
        {
            await tcpClient.ConnectAsync(address, port, ct);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            tcpClient.Dispose();
            var code = ex is OperationCanceledException ? TLinkErrorCode.Cancelled : TLinkErrorCode.Disconnected;
            return Result<DlsPanelSession>.Fail(code, $"TCP connect to {address}:{port} failed: {ex.Message}");
        }

        var stream = tcpClient.GetStream();
        var pipe = new StreamDuplexPipe(stream);

        Result<DLSProNetSession> sessionResult;
        try
        {
            sessionResult = await DLSProNetSession.CreateAsync(pipe, loggerFactory, consolePassword, address, ct);

            if (sessionResult.IsSuccess)
            {
                // Bring the device online before handing the session back. This is a separate step
                // from connecting: the panel ignores option reads until it has answered a
                // RequestToTransmitHeader. A failure here is deliberately NOT fatal — the socket and
                // session key are valid, so we return the session (reads will be ignored by the panel
                // until it is online, and the attempt is logged either way) rather than drop a usable
                // connection.
                var online = await sessionResult.Value.BringOnlineAsync(ct);
                var logger = loggerFactory.CreateLogger<DlsPanelSession>();
                if (online.IsSuccess)
                {
                    logger.LogInformation(
                        "DLSProNet device online; handshake returned device type 0x{DeviceType}",
                        online.Value.DeviceType.ToString("X4"));
                    // Prime the link before the caller's first (tunnelled) panel read — see
                    // PrimeAfterOnlineAsync. Best-effort: a failure must not drop a usable connection.
                    var prime = await sessionResult.Value.PrimeAfterOnlineAsync(ct);
                    if (prime.IsFailure)
                        logger.LogDebug(
                            "DLSProNet post-online prime read failed (continuing): {Error}",
                            prime.Error!.Value.Message);

                    // The device drops an idle connection, so keep it alive from here on.
                    sessionResult.Value.StartKeepAlive(DLSProNetSession.DefaultKeepAliveInterval);
                }
                else
                    logger.LogWarning(
                        "DLSProNet online handshake did not complete ({Error}); the panel may ignore reads until the device is online",
                        online.Error!.Value);
            }
        }
        catch
        {
            tcpClient.Dispose();
            throw;
        }

        if (sessionResult.IsFailure)
        {
            tcpClient.Dispose();
            return Result<DlsPanelSession>.Fail(sessionResult.Error!.Value);
        }

        return Result<DlsPanelSession>.Ok(new DlsPanelSession(sessionResult.Value, tcpClient));
    }

    /// <summary>Adapts a duplex <see cref="Stream"/> (a connected socket) to an <see cref="IDuplexPipe"/>.</summary>
    private sealed class StreamDuplexPipe : IDuplexPipe
    {
        public StreamDuplexPipe(Stream stream)
        {
            Input = PipeReader.Create(stream);
            Output = PipeWriter.Create(stream);
        }

        public PipeReader Input { get; }
        public PipeWriter Output { get; }
    }
}

/// <summary>
/// A connected panel session: the device header the panel reported, whether encryption is
/// active, a liveness ping, and a factory for an <see cref="DlsOptionAccessor"/> bound to a
/// parsed option map. Disposing the session closes the underlying socket. The raw
/// instruction/transport layer the session runs on is not exposed.
/// </summary>
public sealed class DlsPanelSession : IAsyncDisposable
{
    private readonly IDLSProNetSession _session;
    private readonly TcpClient _tcpClient;

    internal DlsPanelSession(IDLSProNetSession session, TcpClient tcpClient)
    {
        _session = session;
        _tcpClient = tcpClient;
    }

    /// <summary>
    /// The header of the device that owns the socket, parsed from its first cleartext message. Over IP
    /// this is the communicator (e.g. a TL280), not the panel behind it; see <see cref="PanelHeader"/>.
    /// </summary>
    public DeviceHeader DeviceHeader => _session.DeviceHeader;

    /// <summary>
    /// The header the panel behind the communicator returned during bring-online, or null when it did
    /// not answer. Together with <see cref="DeviceHeader"/> this identifies every device with its own
    /// option store on the connection.
    /// </summary>
    public DeviceHeader? PanelHeader => _session.OnlineHeader;

    /// <summary>True once a session key was derived from the header and encryption is active.</summary>
    public bool EncryptionActive => _session.EncryptionActive;

    /// <summary>
    /// Bind a parsed option map to this session for reading and writing option values. The same
    /// session can back accessors for more than one map — typically one for the panel behind the
    /// communicator (<see cref="DlsOptionTransport.PanelTunnel"/>, the default) and one for the
    /// connected communicator's own options (<see cref="DlsOptionTransport.CommunicatorDirect"/>),
    /// each bound to that module's own archive map. <paramref name="transport"/> selects how the
    /// option store is reached on the wire.
    /// </summary>
    public DlsOptionAccessor CreateOptionAccessor(
        DlsOptionMap map, DlsOptionTransport transport = DlsOptionTransport.PanelTunnel) =>
        new(map, _session, transport);

    /// <summary>
    /// Send a NOP heartbeat to the currently-selected module; a successful result means it answered.
    /// Pass the transport of the module in use so the heartbeat is framed for it — a communicator
    /// module needs <see cref="DlsOptionTransport.CommunicatorDirect"/>, otherwise the panel behind it
    /// NACKs the tunnelled NOP.
    /// </summary>
    public async Task<Result> PingAsync(
        DlsOptionTransport transport = DlsOptionTransport.PanelTunnel, CancellationToken ct = default)
    {
        var reply = await _session.NopAsync(transport, ct);
        return reply.IsSuccess ? Result.Ok() : Result.Fail(reply.Error!.Value);
    }

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        _tcpClient.Dispose();
    }
}
