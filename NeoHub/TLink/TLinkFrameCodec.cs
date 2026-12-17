using DSC.TLink.Extensions;
using System.Buffers;

namespace DSC.TLink;

/// <summary>
/// The shared TLink frame codec (L1): byte-stuffing and the
/// <c>[header] 0x7E [payload] 0x7F</c> frame layout. This is the one invariant
/// both ITv2 and DLSProNet build on. It is pure — no I/O, no wire-boundary
/// detection (length prefix vs. delimiter scan), and no encryption. Those
/// concerns live in an <see cref="ITLinkFraming"/> binding instead.
/// </summary>
internal static class TLinkFrameCodec
{
    private const byte HeaderDelimiter = 0x7E;
    private const byte PayloadDelimiter = 0x7F;
    private const byte Escape = 0x7D;

    /// <summary>
    /// Encode a header and payload into a stuffed TLink frame:
    /// <c>stuff(header) 0x7E stuff(payload) 0x7F</c>.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> header, ReadOnlySpan<byte> payload)
    {
        var stuffedHeader = Stuff(header);
        var stuffedPayload = Stuff(payload);

        var frame = new byte[stuffedHeader.Length + 1 + stuffedPayload.Length + 1];
        stuffedHeader.CopyTo(frame.AsSpan());
        frame[stuffedHeader.Length] = HeaderDelimiter;
        stuffedPayload.CopyTo(frame.AsSpan(stuffedHeader.Length + 1));
        frame[^1] = PayloadDelimiter;
        return frame;
    }

    /// <summary>
    /// Decode a single complete (already de-bounded, already decrypted) frame
    /// into its unstuffed header and payload.
    /// </summary>
    public static Result<TLinkMessage> Decode(ReadOnlySequence<byte> frame)
    {
        var reader = new SequenceReader<byte>(frame);
        var frameHex = new HexBytes(frame.ToArray()).ToString();

        if (!reader.TryReadTo(out ReadOnlySequence<byte> headerSeq, HeaderDelimiter, advancePastDelimiter: true))
            return Result<TLinkMessage>.Fail(TLinkErrorCode.FramingError, "Missing header delimiter 0x7E", frameHex);

        if (!reader.TryReadTo(out ReadOnlySequence<byte> payloadSeq, PayloadDelimiter, advancePastDelimiter: true))
            return Result<TLinkMessage>.Fail(TLinkErrorCode.FramingError, "Missing payload delimiter 0x7F", frameHex);

        var headerResult = Unstuff(headerSeq);
        if (headerResult.IsFailure)
            return Result<TLinkMessage>.Fail(headerResult.Error!.Value);

        var payloadResult = Unstuff(payloadSeq);
        if (payloadResult.IsFailure)
            return Result<TLinkMessage>.Fail(payloadResult.Error!.Value);

        return new TLinkMessage(
            Header: headerResult.Value,
            Payload: payloadResult.Value);
    }

    private static byte[] Stuff(ReadOnlySpan<byte> input)
    {
        var buffer = new ArrayBufferWriter<byte>(input.Length);
        foreach (var b in input)
        {
            switch (b)
            {
                case 0x7D: buffer.Write(new byte[] { 0x7D, 0x00 }); break;
                case 0x7E: buffer.Write(new byte[] { 0x7D, 0x01 }); break;
                case 0x7F: buffer.Write(new byte[] { 0x7D, 0x02 }); break;
                default:   buffer.Write(new byte[] { b });           break;
            }
        }
        return buffer.WrittenSpan.ToArray();
    }

    private static Result<byte[]> Unstuff(ReadOnlySequence<byte> sequence)
    {
        if (sequence.PositionOf(HeaderDelimiter).HasValue)
            return Result<byte[]>.Fail(TLinkErrorCode.EncodingError, "Invalid byte 0x7E in encoded data");
        if (sequence.PositionOf(PayloadDelimiter).HasValue)
            return Result<byte[]>.Fail(TLinkErrorCode.EncodingError, "Invalid byte 0x7F in encoded data");

        var reader = new SequenceReader<byte>(sequence);
        var result = new ArrayBufferWriter<byte>((int)sequence.Length);

        while (!reader.End)
        {
            if (reader.TryReadTo(out ReadOnlySequence<byte> literal, Escape, advancePastDelimiter: true))
            {
                foreach (var segment in literal)
                    result.Write(segment.Span);

                if (!reader.TryRead(out byte escaped))
                    return Result<byte[]>.Fail(TLinkErrorCode.EncodingError, "Unexpected end after escape byte 0x7D");

                byte decoded = escaped switch
                {
                    0x00 => 0x7D,
                    0x01 => 0x7E,
                    0x02 => 0x7F,
                    _ => 0xFF
                };

                if (escaped > 0x02)
                    return Result<byte[]>.Fail(TLinkErrorCode.EncodingError, $"Unknown escape value 0x{escaped:X2}");

                result.Write(new byte[] { decoded });
            }
            else
            {
                foreach (var segment in reader.UnreadSequence)
                    result.Write(segment.Span);
                break;
            }
        }

        return result.WrittenSpan.ToArray();
    }
}
