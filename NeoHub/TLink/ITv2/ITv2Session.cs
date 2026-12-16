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
using DSC.TLink.ITv2.Encryption;
using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using Microsoft.Extensions.Logging;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace DSC.TLink.ITv2;

/// <summary>
/// An ITv2 protocol session over TLink transport.
/// Manages session state, encryption, sequence numbers, and message routing.
/// 
/// Lifecycle:
///   await using var session = await ITv2Session.CreateAsync(pipe, settings, logger, ct);
///   if (session.HandshakeComplete)
///       await foreach (var notification in session.GetNotificationsAsync(ct))
///           // handle notification
///   else
///       // session.CloseReason says why the handshake failed (null if simply cancelled)
/// </summary>
internal sealed class ITv2Session : IITv2Session
{
    private readonly ITLinkTransport _transport;
    private readonly IConnectionSettingsProvider _settingsProvider;
    private readonly ILogger<ITv2Session> _logger;
    private readonly Channel<IMessageData> _notificationChannel;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();

    // Pending receivers for outbound messages awaiting responses
    private readonly List<IMessageReceiver> _pendingReceivers = new();

    // Sequence state
    private byte _localSequence = 1;
    private byte _remoteSequence = 0;
    private byte _commandSequence = 0;

    // Encryption state
    private EncryptionHandler? _encryption;
    private ConnectionSettings? _connectionSettings;

    // Logging scope — set once SessionId is known, covers the rest of the session lifetime
    private IDisposable? _sessionScope;

    // Session readiness — panels blast buffered messages on connect;
    // we ack them but discard notifications until the burst subsides.
    private readonly TaskCompletionSource _sessionReady = new();
    private Timer? _readyTimer;

    private ITv2Session(
        ITLinkTransport transport,
        IConnectionSettingsProvider settingsProvider,
        ILogger<ITv2Session> logger)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _notificationChannel = Channel.CreateUnbounded<IMessageData>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true
        });

        _readyTimer = new Timer(_ =>
        {
            _logger.LogInformation("Session ready — initial message burst complete");
            _sessionReady.TrySetResult();
            _readyTimer?.Dispose();
            _readyTimer = null;
        });
    }

    public string SessionId { get; private set; } = string.Empty;

    public SessionCloseReason? CloseReason { get; private set; }

    /// <summary>True once the handshake has completed and the session is live.</summary>
    public bool HandshakeComplete { get; private set; }

    #region Factory + Handshake

    /// <summary>
    /// Establish a new ITv2 session by performing the handshake sequence. Always returns the
    /// session; inspect <see cref="HandshakeComplete"/> for success and <see cref="CloseReason"/>
    /// for why a failed handshake closed. Dispose the returned session.
    /// </summary>
    public static async Task<ITv2Session> CreateAsync(
        IDuplexPipe pipe,
        IConnectionSettingsProvider settingsProvider,
        ILoggerFactory loggerFactory,
        CancellationToken ct = default)
    {
        var transport = new TLinkTransport(pipe, loggerFactory.CreateLogger<TLinkTransport>());
        var session = new ITv2Session(transport, settingsProvider, loggerFactory.CreateLogger<ITv2Session>());

        var handshakeResult = await session.PerformHandshakeAsync(ct);
        if (handshakeResult.IsFailure)
            // The caller inspects HandshakeComplete/CloseReason; a reportable failure has set
            // CloseReason, a cancellation (shutdown) has not. The session is returned either way
            // so the caller can read SessionId and the reason, then dispose it.
            return session;

        session.HandshakeComplete = true;
        session._logger.LogInformation("Session connected successfully");

        _ = session.ReceivePumpAsync();
        _ = session.HeartbeatLoopAsync();

        return session;
    }

    /// <summary>Thrown mid-handshake when the panel has restarted the handshake (see <see cref="IsPlaintextOpenSession"/>).</summary>
    private sealed class HandshakeRestartException : Exception { }

    private async Task<Result> PerformHandshakeAsync(CancellationToken ct)
    {
        try
        {
            var result = await DoHandshakeAsync(ct);
            if (result.IsFailure)
                // Carry the handshake error into a user-facing reason (e.g. missing access code).
                CloseReason ??= new SessionCloseReason(
                    SessionCloseCategory.HandshakeRejected, result.Error!.Value.Message);
            return result;
        }
        catch (HandshakeRestartException)
        {
            // The panel gave up and started a new handshake; almost always a wrong access code.
            CloseReason = BuildPanelRestartedReason();
            return Result.Fail(TLinkErrorCode.PacketParseError, CloseReason.Message);
        }
        catch (OperationCanceledException)
        {
            // Shutdown or the panel closed the socket: a normal end, nothing to show the user.
            return Result.Fail(TLinkErrorCode.Cancelled, "Handshake was cancelled");
        }
        catch (Exception ex)
        {
            CloseReason ??= new SessionCloseReason(
                SessionCloseCategory.HandshakeRejected, $"Handshake failed: {ex.Message}");
            return Result.Fail(TLinkErrorCode.PacketParseError, $"Handshake failed: {ex.Message}");
        }
    }

    private async Task<Result> DoHandshakeAsync(CancellationToken ct)
    {
        async Task AckInboundCommandAsync(byte commandSequence, byte remoteSenderSeq)
        {
            var response = new CommandResponse { CommandSequence = commandSequence };
            await SendPacketAsync(new ITv2Packet(_localSequence, remoteSenderSeq, response), ct);
        }

        // Send an outbound command and complete the transaction (receive CommandResponse + send SimpleAck).
        async Task SendCommandAsync(ICommandMessage message)
        {
            message.CommandSequence = GetNextCommandSequence();
            var senderSeq = GetNextLocalSequence();
            await SendPacketAsync(new ITv2Packet(senderSeq, _remoteSequence, (IMessageData)message), ct);

            // Receive CommandResponse
            var responsePacket = await ReceivePacketAsync(ct);
            // Send SimpleAck to close the transaction
            await SendSimpleAckAsync(responsePacket.SenderSequence, ct);
        }

        // Steps 1-3: Panel → Us: OpenSession command transaction
        // 1. Receive OpenSession
        var initialPacket = await ReceivePacketAsync(ct);

        SessionId = System.Text.Encoding.UTF8.GetString(_transport.DefaultHeader.Span);
        _sessionScope = _logger.BeginScope(ITv2ConnectionHandler.CreateLogScope(SessionId));
        _logger.LogInformation("Connection from Integration Identification Number {SessionId}", SessionId);
        OpenSession openSession = initialPacket.Message.As<OpenSession>();

        // Resolve per-connection settings now that we know the session ID and encryption type
        _connectionSettings = _settingsProvider.ResolveConnection(SessionId, openSession.EncryptionType);
        if (_connectionSettings == null)
            return Result.Fail(TLinkErrorCode.ConfigurationError,
                $"No valid connection settings for session {SessionId}");

        if (!_connectionSettings.HasEncryptionKey(openSession.EncryptionType))
            return Result.Fail(TLinkErrorCode.ConfigurationError,
                $"Session {SessionId} requires {openSession.EncryptionType} encryption but the access code is not configured");

        _commandSequence = openSession.CommandSequence;

        _logger.LogInformation("Handshake: OpenSession with encryption type {Type}", openSession.EncryptionType);
        // 2. Send CommandResponse
        await AckInboundCommandAsync(openSession.CommandSequence, initialPacket.SenderSequence);
        // 3. Receive SimpleAck
        await ReceivePacketAsync(ct);

        // Steps 4-6: Us → Panel: Echo OpenSession command transaction
        await SendCommandAsync(openSession);

        // Initialize encryption handler (not yet active on the wire)
        SetEncryptionHandler(openSession.EncryptionType);

        // Steps 7-9: Panel → Us: RequestAccess command transaction
        // 7. Receive RequestAccess
        var requestAccessPacket = await ReceivePacketAsync(ct);
        RequestAccess requestAccess = requestAccessPacket.Message.As<RequestAccess>();

        _logger.LogInformation("Handshake: RequestAccess received");

        // Configure outbound encryption IMMEDIATELY — step 8 is encrypted
        _encryption!.ConfigureOutboundEncryption(requestAccess.Initializer);

        // 8. Send CommandResponse (encrypted — first encrypted message)
        await AckInboundCommandAsync(requestAccess.CommandSequence, requestAccessPacket.SenderSequence);
        // 9. Receive SimpleAck
        await ReceivePacketAsync(ct);

        // Steps 10-12: Us → Panel: RequestAccess command transaction
        var ourRequestAccess = new RequestAccess { Initializer = _encryption.ConfigureInboundEncryption() };
        await SendCommandAsync(ourRequestAccess);

        _logger.LogInformation("Handshake complete, encryption active");
        return Result.Ok();
    }

    #endregion

    #region Public API

    public async Task<Result<IMessageData>> SendAsync(IMessageData message, CancellationToken ct = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        await _sessionReady.Task.WaitAsync(linkedCts.Token);
        return await SendMessageAsync(message, linkedCts.Token);
    }

    public async IAsyncEnumerable<IMessageData> GetNotificationsAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownCts.Token);
        await foreach (var notification in _notificationChannel.Reader.ReadAllAsync(linkedCts.Token))
        {
            yield return notification;
        }
    }

    #endregion

    #region Receive Pump

    private async Task ReceivePumpAsync()
    {
        var ct = _shutdownCts.Token;
        try
        {
            _readyTimer!.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);

            await foreach (var tlinkResult in _transport.ReadAllAsync(ct))
            {
                _readyTimer?.Change(TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);

                if (tlinkResult.IsFailure)
                {
                    _logger.LogWarning("TLink error: {Error}", tlinkResult.Error);
                    continue;
                }

                var packetResult = ParseITv2Packet(tlinkResult.Value.Payload);
                if (packetResult.IsFailure)
                {
                    // A wrong encryption key makes every inbound frame decrypt to garbage. When the
                    // panel gives up on the dead encrypted session it restarts the handshake by
                    // sending a fresh, unencrypted OpenSession on the same socket, which we cannot
                    // decrypt. Detect that (CRC-valid OpenSession in the raw bytes) and close so the
                    // panel reconnects cleanly, rather than spinning on parse errors forever.
                    if (_encryption is not null && IsPlaintextOpenSession(tlinkResult.Value.Payload.Span))
                    {
                        CloseReason = BuildPanelRestartedReason();
                        _logger.LogWarning(
                            "Panel restarted the handshake with an unencrypted OpenSession while this session was encrypted. " +
                            "Closing the connection so the panel can reconnect. This usually means the {Type} integration access code " +
                            "does not match {Section}.",
                            EncryptionTypeText() ?? "configured",
                            AccessCodeSectionHint());
                        _shutdownCts.Cancel();
                        break;
                    }

                    _logger.LogWarning("ITv2 parse error: {Error}", packetResult.Error);
                    continue;
                }

                var packet = packetResult.Value;
                _remoteSequence = packet.SenderSequence;

                if (packet.Message is not SimpleAck)
                {
                    // Every non-ack inbound message gets an ack
                    // (We don't support inbound command transactions that would need a CommandResponse)
                    await SendSimpleAckAsync(packet.SenderSequence, ct);
                }

                if (packet.Message is ConnectionEndSession)
                {
                    _logger.LogInformation("Received END_SESSION from panel, shutting down");
                    _shutdownCts.Cancel();
                    break;
                }

                if (_pendingReceivers.Any(receiver => receiver.TryReceive(packet)))
                {
                    CleanupCompletedReceivers();
                    continue;
                }

                // Discard unsolicited notifications during the initial message burst
                if (!_sessionReady.Task.IsCompleted)
                {
                    if (packet.Message is not SimpleAck)
                        _logger.LogDebug("Discarding pre-ready notification: {MessageType}", packet.Message.GetType().Name);
                    continue;
                }

                // Session is ready — publish as notification(s)
                await PublishNotificationsAsync(packet, ct);
            }

            _logger.LogInformation("Transport completed");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogInformation("Receive pump cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fatal error in receive pump");
        }
        finally
        {
            _notificationChannel.Writer.Complete();
        }
    }

    /// <summary>
    /// Publish an inbound message (or expanded multi-message sub-messages) as notifications.
    /// Embedded command responses are routed to pending receivers instead of published.
    /// </summary>
    private async Task PublishNotificationsAsync(ITv2Packet packet, CancellationToken ct)
    {
        if (packet.Message is MultipleMessagePacket multiMsg)
        {
            _logger.LogDebug("Expanding MultipleMessagePacket: {Count} sub-messages", multiMsg.Messages.Length);

            foreach (var subMessage in multiMsg.Messages)
            {
                if (_pendingReceivers.Any(r => r.TryReceiveSubMessage(subMessage)))
                {
                    _logger.LogDebug("Routed sub-message to pending receiver: {MessageType}", subMessage.GetType().Name);
                    CleanupCompletedReceivers();
                    continue;
                }

                _logger.LogDebug("Publishing notification: {MessageType}", subMessage.GetType().Name);
                await _notificationChannel.Writer.WriteAsync(subMessage, ct);
            }
        }
        else
        {
            _logger.LogDebug("Publishing notification: {MessageType}", packet.Message.GetType().Name);
            await _notificationChannel.Writer.WriteAsync(packet.Message, ct);
        }
    }

    private void CleanupCompletedReceivers()
    {
        _pendingReceivers.RemoveAll(r => r.IsCompleted);
    }

    #endregion

    #region Send/Receive Primitives

    /// <summary>
    /// Send a message and wait for the transaction to complete.
    /// For notifications: waits for SimpleAck, returns null.
    /// For commands: waits for command response (sync or async), returns the response.
    /// 
    /// The send lock protects only the send operation, not the response await.
    /// This allows the receive pump to process other messages while we wait.
    /// </summary>
    private async Task<Result<IMessageData>> SendMessageAsync(IMessageData message, CancellationToken ct)
    {
        IMessageReceiver receiver;

        // Lock only protects building/sending the packet and registering the receiver.
        // The response await happens outside the lock.
        await _sendLock.WaitAsync(ct);
        try
        {
            var senderSeq = GetNextLocalSequence();

            if (message is CommandRequestMessage cmdReq)
            {
                var cmdSeq = GetNextCommandSequence();
                cmdReq.CommandSequence = cmdSeq;
                var requestCommand = cmdReq.Request.Command;
                receiver = new CommandRequestReceiver(senderSeq, cmdSeq, requestCommand,
                    MessageFactory.GetMessageType(requestCommand),
                    msg => _notificationChannel.Writer.TryWrite(msg));
            }
            else if (message is ICommandMessage cmd)
            {
                var cmdSeq = GetNextCommandSequence();
                cmd.CommandSequence = cmdSeq;
                receiver = MessageReceiver.CreateCommandReceiver(senderSeq, cmdSeq, cmd.Command);
            }
            else
            {
                receiver = MessageReceiver.CreateNotificationReceiver(senderSeq);
            }

            _pendingReceivers.Add(receiver);

            var packet = new ITv2Packet(senderSeq, _remoteSequence, message);
            var sendResult = await SendPacketAsync(packet, ct);

            if (sendResult.IsFailure)
            {
                receiver.Dispose();
                _pendingReceivers.Remove(receiver);
                return Result<IMessageData>.Fail(sendResult.Error!.Value);
            }
        }
        finally
        {
            _sendLock.Release();
        }

        // Await response outside the lock so heartbeats and other sends aren't blocked
        var response = await receiver.Result(ct);
        return Result<IMessageData>.Ok(response ?? message);
    }

    private async Task<Result> SendPacketAsync(ITv2Packet packet, CancellationToken ct)
    {
        var plaintext = SerializePacket(packet);

        _logger.LogDebug("TX [{SenderSeq}→{ReceiverSeq}] {MessageType}",
            packet.SenderSequence, packet.ReceiverSequence, packet.Message.GetType().Name);
        _logger.LogTrace("TX bytes: {Bytes}", new HexBytes(plaintext));

        var encoded = _encryption?.HandleOutboundData(plaintext) ?? plaintext;
        return await _transport.SendAsync(encoded, ct);
    }

    private async Task SendSimpleAckAsync(byte remoteSenderSeq, CancellationToken ct)
    {
        var ack = new ITv2Packet(_localSequence, remoteSenderSeq, new SimpleAck());
        await SendPacketAsync(ack, ct);
    }

    private async Task<ITv2Packet> ReceivePacketAsync(CancellationToken ct)
    {
        var tlinkResult = await _transport.ReadMessageAsync(ct);
        if (tlinkResult.IsFailure)
            throw new InvalidOperationException($"Transport error during handshake: {tlinkResult.Error}");

        // A handshake response must parse with a valid CRC. If it does not, fail the handshake so
        // the connection closes and the panel can retry, rather than looping on a bad response.
        var packetResult = ParseITv2Packet(tlinkResult.Value.Payload);
        if (packetResult.IsFailure)
        {
            // Once inbound encryption is active, the panel's plaintext restart OpenSession fails to
            // decrypt ("not a complete block"). Recognize it in the raw bytes as a restart.
            if (!string.IsNullOrEmpty(SessionId) && IsPlaintextOpenSession(tlinkResult.Value.Payload.Span))
                throw new HandshakeRestartException();
            throw new InvalidOperationException($"Handshake response rejected: {packetResult.Error!.Value.Message}");
        }

        // A fresh OpenSession after the first one (before inbound encryption is active) is the panel
        // restarting the handshake, not a valid response to the step we are on.
        if (!string.IsNullOrEmpty(SessionId) && packetResult.Value.Message is OpenSession)
            throw new HandshakeRestartException();

        _remoteSequence = packetResult.Value.SenderSequence;
        return packetResult.Value;
    }

    #endregion

    #region Serialization

    private byte[] SerializePacket(ITv2Packet packet)
    {
        var bytes = new List<byte>
        ([
            packet.SenderSequence,
            packet.ReceiverSequence,
            ..packet.Message.Serialize()
        ]);

        ITv2Framing.AddFraming(bytes);
        return bytes.ToArray();
    }

    private Result<ITv2Packet> ParseITv2Packet(ReadOnlyMemory<byte> payload)
    {
        try
        {
            var decrypted = _encryption?.HandleInboundData(payload.ToArray()) ?? payload.ToArray();
            var span = new ReadOnlySpan<byte>(decrypted);
            _logger.LogTrace("RX bytes: {Bytes}", new HexBytes(decrypted));
            ITv2Framing.RemoveFraming(ref span);

            byte senderSeq = span.PopByte();
            byte receiverSeq = span.PopByte();
            var message = MessageFactory.DeserializeMessage(span);

            _logger.LogDebug("RX [{SenderSeq}→{ReceiverSeq}] {MessageType}",
                senderSeq, receiverSeq, message.GetType().Name);

            if (_logger.IsEnabled(LogLevel.Debug) && message is not SimpleAck)
                _logger.LogDebug("RX detail: {Message}", new MessageLog(message));

            return new ITv2Packet(senderSeq, receiverSeq, message);
        }
        catch (Exception ex)
        {
            var detail = ex is TypeInitializationException { InnerException: { } inner }
                ? $"{ex.Message} → {inner.Message}"
                : ex.Message;

            return Result<ITv2Packet>.Fail(
                TLinkErrorCode.PacketParseError,
                $"Failed to parse ITv2 packet: {detail}");
        }
    }

    #endregion

    #region State Management

    /// <summary>
    /// True when the raw (undecrypted) payload is a CRC-valid OpenSession. Used to recognize a
    /// panel that has restarted the handshake in plaintext while we still have encryption active.
    /// The framing CRC check makes false positives (random decrypt garbage) effectively impossible.
    /// </summary>
    internal static bool IsPlaintextOpenSession(ReadOnlySpan<byte> payload)
    {
        try
        {
            var span = payload;
            ITv2Framing.RemoveFraming(ref span); // throws on a CRC mismatch
            if (span.Length < 4)
                return false;
            span.PopByte(); // sender sequence
            span.PopByte(); // receiver sequence
            ushort command = (ushort)((span[0] << 8) | span[1]);
            return command == (ushort)ITv2Command.Connection_Open_Session;
        }
        catch
        {
            return false;
        }
    }

    private string? EncryptionTypeText() => _connectionSettings?.EncryptionType switch
    {
        EncryptionType.Type1 => "Type 1",
        EncryptionType.Type2 => "Type 2",
        _ => null
    };

    private string AccessCodeSectionHint() => _connectionSettings?.EncryptionType switch
    {
        EncryptionType.Type1 => "[851][423/450/477/504]",
        EncryptionType.Type2 => "[851][700-703]",
        _ => "the integration access code section"
    };

    private SessionCloseReason BuildPanelRestartedReason()
    {
        var typeText = EncryptionTypeText();
        var codeName = typeText is null
            ? "integration access code"
            : $"{typeText} integration access code";
        var message =
            $"The panel keeps restarting the connection and is not staying connected. The {codeName} " +
            "in NeoHub probably does not match the one programmed on the panel.";
        return new SessionCloseReason(SessionCloseCategory.PanelRestarted, message);
    }

    private byte GetNextLocalSequence() => ++_localSequence;
    private byte GetNextCommandSequence() => ++_commandSequence;

    private void SetEncryptionHandler(EncryptionType type)
    {
        if (_encryption is not null)
            throw new InvalidOperationException("Encryption already initialized");

        _encryption = type switch
        {
            EncryptionType.Type1 => new Type1EncryptionHandler(_connectionSettings!),
            EncryptionType.Type2 => new Type2EncryptionHandler(_connectionSettings!),
            _ => throw new NotSupportedException($"Unsupported encryption type: {type}")
        };

        _logger.LogInformation("Encryption handler initialized: {Type}", type);
    }

    #endregion

    #region Heartbeat

    private async Task HeartbeatLoopAsync()
    {
        var ct = _shutdownCts.Token;
        try
        {
            await _sessionReady.Task.WaitAsync(ct);

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(100), ct);
                await SendAsync(new ConnectionPoll(), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogInformation("Heartbeat loop cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in heartbeat loop");
        }
    }

    #endregion

    #region Disposal

    public async ValueTask DisposeAsync()
    {
        if (_sessionReady.Task.IsCompletedSuccessfully)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var senderSeq = GetNextLocalSequence();
                var packet = new ITv2Packet(senderSeq, _remoteSequence, new ConnectionEndSession());
                await SendPacketAsync(packet, cts.Token);
                _logger.LogInformation("END_SESSION sent");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to send END_SESSION (transport may already be closed)");
            }
        }

        _shutdownCts.Cancel();

        _readyTimer?.Dispose();
        _notificationChannel.Writer.Complete();

        foreach (var receiver in _pendingReceivers)
            receiver.Dispose();
        _pendingReceivers.Clear();

        _sendLock.Dispose();
        _shutdownCts.Dispose();
        _encryption?.Dispose();
        _sessionScope?.Dispose();

        await _transport.DisposeAsync();
    }

    #endregion
}

