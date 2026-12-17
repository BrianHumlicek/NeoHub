using System.Buffers;

namespace DSC.TLink;

/// <summary>
/// The transport binding (L2) layered over the shared <see cref="TLinkFrameCodec"/>:
/// how a frame is bounded on the wire and, where applicable, encrypted.
///
/// The two DSC stacks differ on a single axis — whether encryption covers the
/// whole frame or only the inner body:
/// <list type="bullet">
/// <item><description>ITv2 encrypts only the body (in its session layer), so the
/// delimiters stay in cleartext and inbound frames are bounded by scanning for
/// 0x7F with no length prefix (<see cref="PlainTLinkFraming"/>).</description></item>
/// <item><description>DLSProNet encrypts the whole frame, hiding the delimiters,
/// so it needs a length prefix to find frame boundaries.</description></item>
/// </list>
/// Everything else (the length-vs-delimiter boundary, header-in-cleartext vs.
/// header-inside-cipher) follows from that one choice.
/// </summary>
internal interface ITLinkFraming
{
    /// <summary>
    /// Try to pull one complete frame's plaintext bytes (ready for
    /// <see cref="TLinkFrameCodec.Decode"/>) from the receive buffer.
    /// Returns false when more data is needed, leaving <paramref name="buffer"/>
    /// unchanged. On true, <paramref name="buffer"/> is advanced past the consumed
    /// bytes and <paramref name="frame"/> carries the plaintext frame — or a
    /// failure, e.g. a decryption error.
    /// </summary>
    bool TryReadFrame(ref ReadOnlySequence<byte> buffer, out Result<ReadOnlySequence<byte>> frame);

    /// <summary>
    /// Produce the exact wire bytes for an encoded frame (from
    /// <see cref="TLinkFrameCodec.Encode"/>), applying any length prefix and/or
    /// encryption this binding requires.
    /// </summary>
    Result<byte[]> WriteFrame(byte[] encodedFrame);
}

/// <summary>
/// ITv2-style framing: delimiters are in cleartext, so inbound frames are bounded
/// by the 0x7F delimiter and there is no length prefix or transport-level
/// encryption (ITv2 encrypts the inner body in its session layer, not here).
/// </summary>
internal sealed class PlainTLinkFraming : ITLinkFraming
{
    public static readonly PlainTLinkFraming Instance = new();

    public bool TryReadFrame(ref ReadOnlySequence<byte> buffer, out Result<ReadOnlySequence<byte>> frame)
    {
        var position = buffer.PositionOf((byte)0x7F);
        if (!position.HasValue)
        {
            frame = default;
            return false;
        }

        var endInclusive = buffer.GetPosition(1, position.Value);
        frame = buffer.Slice(buffer.Start, endInclusive);
        buffer = buffer.Slice(endInclusive);
        return true;
    }

    public Result<byte[]> WriteFrame(byte[] encodedFrame) => encodedFrame;
}
