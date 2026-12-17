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

using DSC.TLink.Extensions;
using Microsoft.Extensions.Logging;
using System.IO.Pipelines;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// A sequential DLSProNet client session over TLink transport.
///
/// DLS is the initiator: after the TCP connection opens, the panel sends a
/// cleartext device header as its first frame. The session parses it, derives
/// the AES session key (when the panel advertises a KeyID) via
/// <see cref="AESKeyGenerator"/>, activates whole-frame encryption on the
/// transport, and from then on exchanges encrypted command/response frames
/// wrapped in the client console header.
///
/// Lifecycle:
///   var result = await DLSProNetSession.CreateAsync(pipe, loggerFactory, ct: ct);
///   if (result.IsSuccess)
///   {
///       var session = result.Value;
///       var reply = await session.ExchangeAsync(commandPayload, ct);
///   }
/// </summary>
internal sealed class DLSProNetSession : IDLSProNetSession
{
    // Console-header lead byte: 0x01 selects "data mode" for client → panel frames.
    private const byte DataMode = 0x01;

    private readonly DLSTLinkTransport _transport;
    private readonly ILogger<DLSProNetSession> _logger;
    private readonly byte[] _outboundHeader;
    private readonly SemaphoreSlim _exchangeLock = new(1, 1);

    private DLSProNetSession(
        DLSTLinkTransport transport,
        ILogger<DLSProNetSession> logger,
        DeviceHeader deviceHeader,
        bool encryptionActive,
        ushort installerCode)
    {
        _transport = transport;
        _logger = logger;
        DeviceHeader = deviceHeader;
        EncryptionActive = encryptionActive;

        // client → panel console header: [data mode][installer code high][installer code low]
        _outboundHeader = new byte[] { DataMode, installerCode.HighByte(), installerCode.LowByte() };
    }

    public DeviceHeader DeviceHeader { get; }

    public bool EncryptionActive { get; }

    /// <summary>
    /// Connect a DLSProNet session: read the panel's cleartext device header,
    /// derive and activate the session key, and return the ready session.
    /// </summary>
    public static async Task<Result<DLSProNetSession>> CreateAsync(
        IDuplexPipe pipe,
        ILoggerFactory loggerFactory,
        ushort installerCode = 0xCAFE,
        CancellationToken ct = default)
    {
        var transport = new DLSTLinkTransport(pipe, loggerFactory.CreateLogger<DLSTLinkTransport>());
        var logger = loggerFactory.CreateLogger<DLSProNetSession>();

        // 1. The panel sends its cleartext device header first.
        var headerResult = await transport.ReadMessageAsync(ct);
        if (headerResult.IsFailure)
        {
            await transport.DisposeAsync();
            return Result<DLSProNetSession>.Fail(headerResult.Error!.Value);
        }

        // 2. Parse it through the production DLSProNet header parser.
        DeviceHeader deviceHeader;
        try
        {
            deviceHeader = DLSProNetHeader.ParseInitialHeader(headerResult.Value.Payload.ToArray().ToList());
        }
        catch (Exception ex)
        {
            await transport.DisposeAsync();
            return Result<DLSProNetSession>.Fail(
                TLinkErrorCode.PacketParseError, $"Device header parse failed: {ex.Message}");
        }

        // 3. Derive and activate the session key when the panel advertises one.
        bool encryptionActive = false;
        if (deviceHeader.KeyID is { Length: > 0 })
        {
            var key = AESKeyGenerator.FromDeviceHeader(deviceHeader);
            transport.ActivateEncryption(key);
            encryptionActive = true;
            logger.LogInformation("DLSProNet session key derived from device header; encryption active");
        }
        else
        {
            logger.LogWarning("Device header advertised no KeyID; continuing without encryption");
        }

        return new DLSProNetSession(transport, logger, deviceHeader, encryptionActive, installerCode);
    }

    public async Task<Result<ReadOnlyMemory<byte>>> ExchangeAsync(
        ReadOnlyMemory<byte> commandPayload, CancellationToken ct = default)
    {
        await _exchangeLock.WaitAsync(ct);
        try
        {
            var sendResult = await _transport.SendAsync(_outboundHeader, commandPayload, ct);
            if (sendResult.IsFailure)
                return Result<ReadOnlyMemory<byte>>.Fail(sendResult.Error!.Value);

            var readResult = await _transport.ReadMessageAsync(ct);
            if (readResult.IsFailure)
                return Result<ReadOnlyMemory<byte>>.Fail(readResult.Error!.Value);

            return Result<ReadOnlyMemory<byte>>.Ok(readResult.Value.Payload);
        }
        finally
        {
            _exchangeLock.Release();
        }
    }

    public async Task<Result<DLSProNetInstruction>> SendCommandAsync(
        DLSProNetInstruction request, CancellationToken ct = default)
    {
        var exchange = await ExchangeAsync(request.Encode(), ct);
        if (exchange.IsFailure)
            return Result<DLSProNetInstruction>.Fail(exchange.Error!.Value);

        var decoded = DLSProNetInstruction.Decode(exchange.Value.Span);
        if (decoded.IsFailure)
            return decoded;

        var nack = DLSProNetNack.Check(decoded.Value);
        if (nack.IsFailure)
            return Result<DLSProNetInstruction>.Fail(nack.Error!.Value);

        return decoded;
    }

    public Task<Result<DLSProNetInstruction>> NopAsync(CancellationToken ct = default)
        => SendCommandAsync(new DLSProNetInstruction(DLSProNetCommand.NOP, ReadOnlyMemory<byte>.Empty), ct);

    public async ValueTask DisposeAsync()
    {
        _exchangeLock.Dispose();
        await _transport.DisposeAsync();
    }
}
