using DSC.TLink.Extensions;
using Microsoft.Extensions.Logging;
using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;

namespace DSC.TLink;

/// <summary>
/// TLink transport over an <see cref="IDuplexPipe"/>. Owns the pipe I/O and the
/// default-header capture, and composes two collaborators for the protocol work:
/// the shared <see cref="TLinkFrameCodec"/> (byte-stuffing and the
/// <c>[header] 0x7E [payload] 0x7F</c> layout) and an <see cref="ITLinkFraming"/>
/// binding that decides the wire boundary and any encryption.
///
/// With the default <see cref="PlainTLinkFraming"/> this is the ITv2 transport
/// (delimiter-bounded, no transport encryption). DLSProNet supplies a
/// length-prefixed, whole-frame-AES binding instead.
/// </summary>
internal sealed class TLinkTransport : ITLinkTransport
{
    private readonly IDuplexPipe _pipe;
    private readonly ILogger _logger;
    private readonly ITLinkFraming _framing;
    private ReadOnlyMemory<byte> _defaultHeader;
    private bool _headerCaptured;

    public TLinkTransport(IDuplexPipe pipe, ILogger logger, ITLinkFraming? framing = null)
    {
        _pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _framing = framing ?? PlainTLinkFraming.Instance;
    }

    public ReadOnlyMemory<byte> DefaultHeader => _defaultHeader;

    #region Inbound

    public async IAsyncEnumerable<Result<TLinkMessage>> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var result = await ReadMessageAsync(cancellationToken);
            if (result.IsFailure)
                yield break;

            yield return result;
        }
    }

    public async Task<Result<TLinkMessage>> ReadMessageAsync(CancellationToken cancellationToken = default)
    {
        var reader = _pipe.Input;

        while (true)
        {
            ReadResult readResult;
            try
            {
                readResult = await reader.ReadAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return Result<TLinkMessage>.Fail(TLinkErrorCode.Cancelled, "Read was cancelled");
            }

            var buffer = readResult.Buffer;
            bool frameRead = false;

            try
            {
                if (_framing.TryReadFrame(ref buffer, out var frameResult))
                {
                    frameRead = true;
                    if (frameResult.IsFailure)
                    {
                        _logger.LogWarning("Inbound framing failed: {Error}", frameResult.Error);
                        return Result<TLinkMessage>.Fail(frameResult.Error!.Value);
                    }

                    var rawFrame = frameResult.Value;
                    _logger.LogTrace("Recv {Frame}", new HexBytes(rawFrame.ToArray()));

                    var parseResult = TLinkFrameCodec.Decode(rawFrame);
                    if (parseResult.IsSuccess)
                    {
                        if (!_headerCaptured)
                        {
                            _defaultHeader = parseResult.Value.Header;
                            _headerCaptured = true;
                        }
                        _logger.LogTrace("Recv payload {Payload}", new HexBytes(parseResult.Value.Payload));
                    }

                    return parseResult;
                }
            }
            finally
            {
                // Mark the leftover bytes as examined only when they hold no complete frame. After a frame,
                // they may already contain the next one, and examining them would make the next read
                // wait for the peer to send more.
                reader.AdvanceTo(buffer.Start, frameRead ? buffer.Start : buffer.End);
            }

            if (readResult.IsCompleted)
            {
                _logger.LogInformation("Transport completed (remote closed)");
                return Result<TLinkMessage>.Fail(TLinkErrorCode.Disconnected, "Transport completed");
            }
        }
    }

    #endregion

    #region Outbound

    public Task<Result> SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        => SendAsync(_defaultHeader, payload, cancellationToken);

    public async Task<Result> SendAsync(
        ReadOnlyMemory<byte> header,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken = default)
    {
        var encodedFrame = TLinkFrameCodec.Encode(header.Span, payload.Span);

        var writeResult = _framing.WriteFrame(encodedFrame);
        if (writeResult.IsFailure)
            return Result.Fail(writeResult.Error!.Value);

        try
        {
            _logger.LogTrace("Sent {Packet}", new HexBytes(writeResult.Value));
            await _pipe.Output.WriteAsync(writeResult.Value, cancellationToken);
            return Result.Ok();
        }
        catch (OperationCanceledException)
        {
            return Result.Fail(TLinkErrorCode.Cancelled, "Send was cancelled");
        }
        catch (Exception ex)
        {
            return Result.Fail(TLinkErrorCode.Disconnected, $"Send failed: {ex.Message}");
        }
    }

    #endregion

    public ValueTask DisposeAsync()
    {
        _pipe.Input.Complete();
        _pipe.Output.Complete();
        return ValueTask.CompletedTask;
    }
}
