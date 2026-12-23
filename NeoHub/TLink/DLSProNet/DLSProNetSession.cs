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
using System.Net;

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

    // Panel number on the connection. DLS reaches an IP panel over its "networked"
    // instruction helper, which tags every command with a panel number; for a single
    // point-to-point IP connection that number is 1 (confirmed against real DLS traffic).
    private const byte NetworkPanelNumber = 1;

    // Bring-online is answered immediately by the panel in the capture, but DLS allows a
    // handful of retries (maxretry=6) because the communicator can return a short "not yet"
    // reply before the panel behind it produces its device header. We mirror that bound.
    private const int MaxOnlineAttempts = 6;

    private readonly DLSTLinkTransport _transport;
    private readonly ILogger<DLSProNetSession> _logger;
    private readonly byte[] _outboundHeader;
    private readonly ushort _consolePassword;
    private readonly IPAddress? _panelAddress;
    private readonly SemaphoreSlim _exchangeLock = new(1, 1);

    // The short-legacy RequestToTransmitHeader carries a two-byte zero argument (confirmed against
    // the DLS capture: the working legacy header request body is 05-21-00-00 + CRC).
    private static readonly byte[] ShortLegacyHeaderRequestData = new byte[] { 0x00, 0x00 };

    // Per-command counter the panel echoes; starts at 0 and advances under _exchangeLock.
    private ushort _sequenceNumber;

    // Latched during bring-online: true once the panel has answered the short-legacy framing (and
    // rejected the networked framing). All later commands then use short-legacy framing too, because
    // a communicator that speaks that dialect NACKs the networked envelope with a 0x51 CRC error.
    private bool _useShortLegacyFraming;

    // Keepalive state. The module last addressed decides which NOP keeps the link alive, as in DLS.
    private readonly CancellationTokenSource _keepAliveCts = new();
    private Task _keepAliveTask = Task.CompletedTask;
    private DlsOptionTransport _lastTransport = DlsOptionTransport.CommunicatorDirect;
    private long _lastActivity = Environment.TickCount64;

    private DLSProNetSession(
        DLSTLinkTransport transport,
        ILogger<DLSProNetSession> logger,
        DeviceHeader deviceHeader,
        bool encryptionActive,
        ushort consolePassword,
        IPAddress? panelAddress)
    {
        _transport = transport;
        _logger = logger;
        DeviceHeader = deviceHeader;
        EncryptionActive = encryptionActive;
        _consolePassword = consolePassword;
        _panelAddress = panelAddress;

        // client → panel console header: [data mode][console password high][console password low].
        // The DLS default console password is 0xCAFE; AddConsoleHeader emits exactly these bytes.
        _outboundHeader = new byte[] { DataMode, consolePassword.HighByte(), consolePassword.LowByte() };
    }

    public DeviceHeader DeviceHeader { get; }

    public bool EncryptionActive { get; }

    /// <inheritdoc />
    public bool UsesShortLegacyFraming => _useShortLegacyFraming;

    /// <summary>
    /// True once the post-header "bring online" handshake has been answered with a device
    /// header. The panel ignores option reads until the device is online, so a session that is
    /// connected and encrypted but not online will see reads time out.
    /// </summary>
    public bool IsOnline { get; private set; }

    /// <summary>
    /// The device header returned by the online handshake (<see cref="DLSProNetCommand.RequestToTransmitHeader"/>).
    /// For an IP connection to a communicator this is the bridged panel behind it, so it (not the
    /// communicator's own <see cref="DeviceHeader"/>) identifies the panel that answers reads. Null
    /// until the handshake succeeds.
    /// </summary>
    public DeviceHeader? OnlineHeader { get; private set; }

    /// <summary>
    /// Connect a DLSProNet session: read the panel's cleartext device header,
    /// derive and activate the session key, and return the ready session.
    /// </summary>
    public static async Task<Result<DLSProNetSession>> CreateAsync(
        IDuplexPipe pipe,
        ILoggerFactory loggerFactory,
        ushort consolePassword = 0xCAFE,
        IPAddress? panelAddress = null,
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

        return new DLSProNetSession(transport, logger, deviceHeader, encryptionActive, consolePassword, panelAddress);
    }

    /// <summary>
    /// Bring the device online after connecting. DLS does not read options until it has sent a
    /// <see cref="DLSProNetCommand.RequestToTransmitHeader"/> (command 33, no data) and received a
    /// device header in reply; until then the panel silently ignores commands. This mirrors the DLS
    /// client's RequestToTransmitHeaderInstruction, whose response handler treats the reply buffer
    /// as an initial header. On success <see cref="IsOnline"/> becomes true and <see cref="OnlineHeader"/>
    /// holds the returned header (for an IP connection, the bridged panel behind the communicator).
    ///
    /// Runs under <see cref="_exchangeLock"/> and advances the sequence counter, exactly like an
    /// ordinary command, so it stays ordered with everything that follows. Kept separate from
    /// <see cref="CreateAsync"/> so connecting (socket + key) and going online (a round trip the
    /// panel must answer) stay distinct steps, as they are in the DLS client's own state machine.
    /// </summary>
    public async Task<Result<DeviceHeader>> BringOnlineAsync(CancellationToken ct = default)
    {
        await _exchangeLock.WaitAsync(ct);
        try
        {
            // Step 1: validate the console password (DLS "About to send access code").
            // The panel ignores the relayed RequestToTransmitHeader until the console
            // session is authenticated, which is why a bare 0x21 saw no reply.
            var access = await exchangeConsoleLockedAsync(
                DlsConsoleFrame.AccessCodeCommand,
                DlsConsoleFrame.NibbleExpand(_consolePassword),
                "access-code",
                DlsConsoleFrame.AccessCodeResponseCommand,
                ct);
            if (access.IsFailure)
                return Result<DeviceHeader>.Fail(access.Error!.Value);

            // Step 2: route the console session to the panel behind the GS/IP communicator
            // (DLS ConnectToPanelThroughGS). Body is the panel's own IPv4 address.
            if (_panelAddress is null)
                return Result<DeviceHeader>.Fail(
                    TLinkErrorCode.PacketParseError,
                    "Cannot bring online: panel address is unknown (needed for the connect-through-GS step)");

            var connect = await exchangeConsoleLockedAsync(
                DlsConsoleFrame.ConnectThroughGsCommand,
                _panelAddress.GetAddressBytes(),
                "connect-through-GS",
                DlsConsoleFrame.ConnectThroughGsResponseCommand,
                ct);
            if (connect.IsFailure)
                return Result<DeviceHeader>.Fail(connect.Error!.Value);

            // Step 3: relay RequestToTransmitHeader (0x21) and read back the panel's device header.
            // DLS first tries the networked framing (its GS path). A communicator that speaks the
            // Short-Legacy dialect rejects that with a 0x51 CRC NACK (body 04-51-01-..), so on the
            // first reply that is not a header we switch to short-legacy framing (command 0x21 with a
            // 00-00 argument) and stay there — exactly as the DLS client falls back from the GS request
            // to the legacy request before the panel returns its header. The reply to a correct request
            // is the bridged panel's device header. Retry up to MaxOnlineAttempts (DLS maxretry=6).
            bool legacy = false;
            byte[]? lastBody = null;
            for (int attempt = 1; attempt <= MaxOnlineAttempts; attempt++)
            {
                byte[] instruction;
                if (legacy)
                {
                    instruction = new DLSProNetInstruction(
                        DLSProNetCommand.RequestToTransmitHeader, ShortLegacyHeaderRequestData)
                        .EncodeShortLegacy();
                }
                else
                {
                    ushort sequence = _sequenceNumber++;
                    instruction = new DLSProNetInstruction(
                        DLSProNetCommand.RequestToTransmitHeader, ReadOnlyMemory<byte>.Empty)
                        .Encode(sequence, NetworkPanelNumber);
                }

                var relayFrame = DlsConsoleFrame.BuildRelay(instruction);
                _logger.LogDebug(
                    "DLSProNet RequestToTransmitHeader relay attempt {Attempt} ({Framing}) payload [{Frame}]",
                    attempt, legacy ? "short-legacy" : "networked", BitConverter.ToString(relayFrame));

                var exchange = await exchangeLockedAsync(relayFrame, ct);
                if (exchange.IsFailure)
                    return Result<DeviceHeader>.Fail(exchange.Error!.Value);

                var relay = DlsConsoleFrame.Parse(exchange.Value.Span);
                if (relay.IsFailure)
                    return Result<DeviceHeader>.Fail(relay.Error!.Value);

                if (relay.Value.Command != DlsConsoleFrame.RelayResponseCommand)
                    return Result<DeviceHeader>.Fail(
                        TLinkErrorCode.PacketParseError,
                        $"Online relay reply had command 0x{relay.Value.Command:X4}, expected 0x{DlsConsoleFrame.RelayResponseCommand:X4}");

                lastBody = relay.Value.Body;
                _logger.LogDebug(
                    "DLSProNet RequestToTransmitHeader relay reply body [{Body}]", BitConverter.ToString(lastBody));

                try
                {
                    var header = DLSProNetHeader.ParseInitialHeader(lastBody.ToList());
                    OnlineHeader = header;
                    IsOnline = true;
                    _useShortLegacyFraming = legacy;
                    _logger.LogInformation(
                        "DLSProNet device online ({Framing} framing)", legacy ? "short-legacy" : "networked");
                    return Result<DeviceHeader>.Ok(header);
                }
                catch (Exception)
                {
                    // Not a header: the communicator's 04-51-.. NACK (short-legacy CRC error) or a
                    // not-yet-ready reply. Switch to short-legacy framing after the first rejection
                    // and keep trying in that dialect.
                    legacy = true;
                }
            }

            var lastBodyText = lastBody is null ? "<none>" : BitConverter.ToString(lastBody);
            return Result<DeviceHeader>.Fail(
                TLinkErrorCode.PacketParseError,
                $"RequestToTransmitHeader relay never returned a device header after {MaxOnlineAttempts} attempts; last reply body [{lastBodyText}]");
        }
        finally
        {
            _exchangeLock.Release();
        }
    }

    /// <summary>
    /// Send one console command (not a relayed instruction) and validate the reply: the caller
    /// must hold <see cref="_exchangeLock"/>. Requires the reply to carry
    /// <paramref name="expectedResponseCommand"/> with a status byte of 0 (accepted).
    /// </summary>
    private async Task<Result> exchangeConsoleLockedAsync(
        ushort command, byte[] body, string step, ushort expectedResponseCommand, CancellationToken ct)
    {
        var frame = DlsConsoleFrame.Build(command, body);
        _logger.LogDebug("DLSProNet console {Step} request payload [{Frame}]", step, BitConverter.ToString(frame));

        var exchange = await exchangeLockedAsync(frame, ct);
        if (exchange.IsFailure)
            return Result.Fail(exchange.Error!.Value);

        var reply = DlsConsoleFrame.Parse(exchange.Value.Span);
        if (reply.IsFailure)
            return Result.Fail(reply.Error!.Value);

        if (reply.Value.Command != expectedResponseCommand)
            return Result.Fail(
                TLinkErrorCode.PacketParseError,
                $"Console {step} reply had command 0x{reply.Value.Command:X4}, expected 0x{expectedResponseCommand:X4}");

        if (reply.Value.Body.Length < 1 || reply.Value.Body[0] != 0)
            return Result.Fail(
                TLinkErrorCode.PacketParseError,
                $"Console {step} rejected by panel (status 0x{(reply.Value.Body.Length > 0 ? reply.Value.Body[0] : 0xFF):X2})");

        return Result.Ok();
    }

    public async Task<Result<ReadOnlyMemory<byte>>> ExchangeAsync(
        ReadOnlyMemory<byte> commandPayload, CancellationToken ct = default)
    {
        await _exchangeLock.WaitAsync(ct);
        try
        {
            return await exchangeLockedAsync(commandPayload, ct);
        }
        finally
        {
            _exchangeLock.Release();
        }
    }

    public async Task<Result<DLSProNetInstruction>> SendCommandAsync(
        DLSProNetInstruction request, CancellationToken ct = default)
    {
        await _exchangeLock.WaitAsync(ct);
        try
        {
            // The panel echoes this sequence number (networked framing only); we match it on the
            // reply below. Short-legacy framing carries no sequence, but the counter still advances
            // so a session that mixes framings keeps a monotonic count.
            ushort sequence = _sequenceNumber++;
            _lastTransport = DlsOptionTransport.PanelTunnel;

            // Match the framing the panel accepted at bring-online: short-legacy communicators NACK
            // the networked envelope. Every DLSProNet instruction then travels inside a console relay
            // frame (command 0x0007); the panel answers with a relay reply (0x0003).
            var instructionFrame = _useShortLegacyFraming
                ? request.EncodeShortLegacy()
                : request.Encode(sequence, NetworkPanelNumber);
            var relayFrame = DlsConsoleFrame.BuildRelay(instructionFrame);
            _logger.LogDebug(
                "DLSProNet command seq={Sequence} cmd=0x{Command:X4} ({Framing}) relay payload [{Frame}]",
                sequence, request.Command, _useShortLegacyFraming ? "short-legacy" : "networked",
                BitConverter.ToString(relayFrame));

            var exchange = await exchangeLockedAsync(relayFrame, ct);
            if (exchange.IsFailure)
                return Result<DLSProNetInstruction>.Fail(exchange.Error!.Value);

            _logger.LogDebug(
                "DLSProNet relay reply payload [{Payload}]", BitConverter.ToString(exchange.Value.ToArray()));

            var relay = DlsConsoleFrame.Parse(exchange.Value.Span);
            if (relay.IsFailure)
                return Result<DLSProNetInstruction>.Fail(relay.Error!.Value);

            if (relay.Value.Command != DlsConsoleFrame.RelayResponseCommand)
                return Result<DLSProNetInstruction>.Fail(
                    TLinkErrorCode.PacketParseError,
                    $"Relay reply had command 0x{relay.Value.Command:X4}, expected 0x{DlsConsoleFrame.RelayResponseCommand:X4}");

            DLSProNetInstruction instruction;
            if (_useShortLegacyFraming)
            {
                // Short-legacy responses carry no sequence number to match; the panel answers in order.
                var decoded = DLSProNetInstruction.DecodeShortLegacy(relay.Value.Body);
                if (decoded.IsFailure)
                    return Result<DLSProNetInstruction>.Fail(decoded.Error!.Value);
                instruction = decoded.Value;
            }
            else
            {
                var decoded = DLSProNetInstruction.Decode(relay.Value.Body);
                if (decoded.IsFailure)
                    return Result<DLSProNetInstruction>.Fail(decoded.Error!.Value);

                var (responseSequence, _, inst) = decoded.Value;
                if (responseSequence != sequence)
                    return Result<DLSProNetInstruction>.Fail(
                        TLinkErrorCode.PacketParseError,
                        $"Response sequence 0x{responseSequence:X4} does not match request 0x{sequence:X4}");
                instruction = inst;
            }

            var nack = DLSProNetNack.Check(instruction);
            if (nack.IsFailure)
                return Result<DLSProNetInstruction>.Fail(nack.Error!.Value);

            return Result<DLSProNetInstruction>.Ok(instruction);
        }
        finally
        {
            _exchangeLock.Release();
        }
    }

    /// <summary>
    /// Send one framed payload and return the panel's next message payload. The caller must
    /// hold <see cref="_exchangeLock"/>: both the raw <see cref="ExchangeAsync"/> and the typed
    /// <see cref="SendCommandAsync"/> funnel through here, so a command and its reply are never
    /// interleaved with another exchange.
    /// </summary>
    private async Task<Result<ReadOnlyMemory<byte>>> exchangeLockedAsync(
        ReadOnlyMemory<byte> commandPayload, CancellationToken ct)
    {
        var sendResult = await _transport.SendAsync(_outboundHeader, commandPayload, ct);
        if (sendResult.IsFailure)
            return Result<ReadOnlyMemory<byte>>.Fail(sendResult.Error!.Value);

        var readResult = await _transport.ReadMessageAsync(ct);
        if (readResult.IsFailure)
            return Result<ReadOnlyMemory<byte>>.Fail(readResult.Error!.Value);

        Volatile.Write(ref _lastActivity, Environment.TickCount64);
        return Result<ReadOnlyMemory<byte>>.Ok(readResult.Value.Payload);
    }

    public async Task<Result<DLSProNetInstruction>> SendDirectCommandAsync(
        DLSProNetInstruction request, CancellationToken ct = default)
    {
        await _exchangeLock.WaitAsync(ct);
        try
        {
            // Direct TLInstructionHelper frame: [length][command][data][checksum], no 0x0007 relay and
            // no networked/short-legacy envelope. This is how DLS reads/writes the directly-connected
            // communicator's own option store (e.g. 0xE009/0xE00A), as opposed to tunnelling to the panel.
            _lastTransport = DlsOptionTransport.CommunicatorDirect;
            var frame = DlsConsoleFrame.BuildDirect(request.Command, request.Data.Span);
            _logger.LogDebug(
                "DLSProNet direct command cmd=0x{Command:X4} payload [{Frame}]",
                request.Command, BitConverter.ToString(frame));

            var exchange = await exchangeLockedAsync(frame, ct);
            if (exchange.IsFailure)
                return Result<DLSProNetInstruction>.Fail(exchange.Error!.Value);

            _logger.LogDebug(
                "DLSProNet direct reply payload [{Payload}]", BitConverter.ToString(exchange.Value.ToArray()));

            var parsed = DlsConsoleFrame.ParseDirect(exchange.Value.Span);
            if (parsed.IsFailure)
                return Result<DLSProNetInstruction>.Fail(parsed.Error!.Value);

            var instruction = new DLSProNetInstruction(parsed.Value.Command, parsed.Value.Data);

            var nack = DLSProNetNack.Check(instruction);
            if (nack.IsFailure)
                return Result<DLSProNetInstruction>.Fail(nack.Error!.Value);

            return Result<DLSProNetInstruction>.Ok(instruction);
        }
        finally
        {
            _exchangeLock.Release();
        }
    }

    // The post-online prime read: the directly-connected IP communicator's own option store,
    // command 0xE009 (upload), reading the IP-module firmware-version sections 0x03DB and 0x03DE.
    // These bytes are exactly the read the genuine DLS client issues post-online (decrypted ground
    // truth: direct frame 00-0B-E0-09-00-03-DB-02-03-DE-02-02-B7; data = range{0x03DB} +
    // range{0x03DE,count=2}, leading 0x00 is the first range's flags). Read-only — writes nothing.
    private const ushort CommunicatorPrimeReadCommand = 0xE009;
    private static readonly byte[] PostOnlinePrimeReadData = { 0x00, 0x03, 0xDB, 0x02, 0x03, 0xDE, 0x02 };

    public async Task<Result> PrimeAfterOnlineAsync(CancellationToken ct = default)
    {
        // Why this exists: on real hardware the panel CLOSES the socket (3 ms, no reply) when a
        // tunnelled short-legacy 0xF1 read is the very FIRST post-online command for certain sections;
        // the byte-identical read succeeds once any direct communicator exchange has primed the link.
        // LIKELY MISDIAGNOSED: later logs fit an idle timeout instead (every drop with a known idle time
        // followed 42 s or more of silence), which StartKeepAlive now prevents. Kept because it is harmless.
        // We send a benign, read-only DIRECT 0xE009 communicator read here to do that priming.
        //
        // CAVEAT (Brian, 2026-12-22): this deliberately DEVIATES from the known DLS pattern. The genuine
        // DLS post-online preamble is a direct E00A access-code WRITE (CAFE), not a read; a read may be
        // enough, but the write could turn out to be required for reasons not yet understood. If a first
        // tunnelled panel read still drops the socket on hardware, replace this prime with the faithful
        // E00A access-code write (DlsConsoleFrame.BuildDirect(0xE00A, body) sent direct; see the
        // dlspronet-console-session-layer memory and FOUND.md UPDATE 6 for the exact bytes).
        var prime = new DLSProNetInstruction(CommunicatorPrimeReadCommand, PostOnlinePrimeReadData);
        var reply = await SendDirectCommandAsync(prime, ct);
        return reply.IsSuccess ? Result.Ok() : Result.Fail(reply.Error!.Value);
    }

    public Task<Result<DLSProNetInstruction>> NopAsync(
        DlsOptionTransport transport = DlsOptionTransport.PanelTunnel, CancellationToken ct = default)
    {
        bool shortLegacy = transport == DlsOptionTransport.PanelTunnel && _useShortLegacyFraming;
        var nop = new DLSProNetInstruction(
            shortLegacy ? DLSProNetCommand.NOPShortLegacy : DLSProNetCommand.NOP, ReadOnlyMemory<byte>.Empty);
        // Route the heartbeat to the selected module: the directly-connected communicator answers a
        // bare direct frame, whereas a tunnelled NOP reaches the panel behind it and NACKs 0x02 when
        // the communicator was the intended target.
        return transport == DlsOptionTransport.CommunicatorDirect
            ? SendDirectCommandAsync(nop, ct)
            : SendCommandAsync(nop, ct);
    }

    /// <summary>How long the link may sit idle before a NOP is sent (DLS: nopDelayMs=10000).</summary>
    public static readonly TimeSpan DefaultKeepAliveInterval = TimeSpan.FromSeconds(10);

    // How long to wait for a keepalive reply before giving the link up as dead.
    private static readonly TimeSpan KeepAliveReplyTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Start sending a NOP whenever the link has been idle for <paramref name="interval"/>. The device
    /// closes an idle connection (seen after 42 s or more without traffic, never at 39 s or less), and
    /// the close only surfaces on the next command. Runs until the session is disposed or the link
    /// fails. Call once, after the device is online.
    /// </summary>
    public void StartKeepAlive(TimeSpan interval) =>
        _keepAliveTask = keepAliveAsync(interval, _keepAliveCts.Token);

    private async Task keepAliveAsync(TimeSpan interval, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var idle = TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _lastActivity));
                if (idle < interval)
                {
                    await Task.Delay(interval - idle, ct);
                    continue;
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(KeepAliveReplyTimeout);
                var reply = await NopAsync(_lastTransport, timeout.Token);
                ct.ThrowIfCancellationRequested();

                // A NACK is still an answer, so the link is alive; anything else means it is not.
                if (reply.IsFailure && reply.Error!.Value.Code != TLinkErrorCode.Nack)
                {
                    _logger.LogWarning(
                        "DLSProNet keepalive failed ({Error}); the connection is lost, reconnect to continue",
                        reply.Error!.Value);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Session disposed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DLSProNet keepalive stopped; the connection is lost, reconnect to continue");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Stop the keepalive before releasing the lock and transport it uses.
        _keepAliveCts.Cancel();
        await _keepAliveTask;
        _keepAliveCts.Dispose();
        _exchangeLock.Dispose();
        await _transport.DisposeAsync();
    }
}
